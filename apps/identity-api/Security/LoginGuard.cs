using System.Security.Cryptography;
using System.Text;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 退避等待中：轉成 429。
public class LoginBackoffException(int retryAfterSeconds) : Exception("登入嘗試過於頻繁")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

// 密碼登入已停用（或停用期間第二步已暫停）：轉成 403。
public class PasswordLoginDisabledException() : Exception("密碼登入已停用");

public readonly record struct LoginSubject(string Key, Guid? MemberId)
{
    public static LoginSubject Member(Guid memberId) => new($"m:{memberId:N}", memberId);

    // 不存在的帳號：以與登入查詢相同的比對方式（完全相符）記錄，只存雜湊。
    public static LoginSubject Unknown(string identifier) =>
        new("u:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identifier))), null);
}

// 密碼與第二因子比對的唯一入口：判斷停用與等待 → 比對 → 計數或歸零，全在同一把帳號列鎖內，並行請求不可能超過門檻。
public class LoginGuard(IdentityApiDbContext dbContext, TimeProvider timeProvider, IHttpContextAccessor httpContextAccessor, LoginAttemptRecorder loginAttemptRecorder, SecurityAudit audit)
{
    public const string RetryAfterItem = "login-backoff-retry-after";
    public const string DisabledSubject = "密碼登入已停用通知";

    public Task<bool> PasswordAsync(LoginSubject subject, string method, Func<bool> verify, bool resetOnSuccess, CancellationToken cancellationToken) =>
        this.PasswordAsync(subject, method, () => Task.FromResult(verify()), resetOnSuccess, cancellationToken);

    public Task<bool> PasswordAsync(
        LoginSubject subject,
        string method,
        Func<Task<bool>> verify,
        bool resetOnSuccess,
        CancellationToken cancellationToken,
        Func<string?>? failureReasonOverride = null) =>
        this.PasswordAsyncInternal(subject, method, verify, resetOnSuccess, cancellationToken, failureReasonOverride);

    private async Task<bool> PasswordAsyncInternal(
        LoginSubject subject,
        string method,
        Func<Task<bool>> verify,
        bool resetOnSuccess,
        CancellationToken cancellationToken,
        Func<string?>? failureReasonOverride) =>
        await this.AttemptAsync(subject, false, method, LoginFailureReasons.InvalidPassword, null, verify, resetOnSuccess, cancellationToken, failureReasonOverride) == true;

    public Task<bool?> PasswordWithCheckAsync(LoginSubject subject, string method, Func<Task<bool>> stillValid, Func<Task<bool>> verify, bool resetOnSuccess, CancellationToken cancellationToken) =>
        this.AttemptAsync(subject, false, method, LoginFailureReasons.InvalidPassword, stillValid, verify, resetOnSuccess, cancellationToken);

    // verify 內的寫入（消耗 TOTP 步進／驗證碼／復原碼）與計數在同一個交易。回傳 null 代表取得列鎖後 stillValid 已不成立。
    public Task<bool?> SecondFactorAsync(Guid memberId, string? recordMethod, Func<Task<bool>>? stillValid, Func<Task<bool>> verify, CancellationToken cancellationToken) =>
        this.AttemptAsync(LoginSubject.Member(memberId), true, recordMethod, LoginFailureReasons.InvalidSecondFactor, stillValid, verify, true, cancellationToken);

    // 寄第二步驗證碼前的檢查（不比對、不計次；時鐘回撥時可能改早放行時間）。
    public async Task EnsureSecondFactorAllowedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var key = LoginSubject.Member(memberId).Key;
        var throttle = await dbContext.LoginThrottles.AsNoTracking().SingleOrDefaultAsync(row => row.AccountKey == key, cancellationToken);
        if (throttle is not null && Suspended(throttle))
        {
            throw new PasswordLoginDisabledException();
        }

        var ip = this.CurrentIp();
        var now = this.Now();
        var backoff = await dbContext.LoginBackoffs.AsNoTracking().SingleOrDefaultAsync(row => row.AccountKey == key && row.Ip == ip, cancellationToken);
        var remaining = await this.ClampBackoffAsync(backoff, now, cancellationToken);
        if (remaining > TimeSpan.Zero)
        {
            throw new LoginBackoffException(Seconds(remaining));
        }
    }

    // 不經密碼比對的完整登入成功（社群登入）：累計歸零，不解除停用。
    public Task SucceededAsync(Guid memberId, CancellationToken cancellationToken) =>
        this.ResetCountersAsync(LoginSubject.Member(memberId).Key, this.CurrentIp(), cancellationToken);

    // 重設／設定密碼：解除停用並清除所有 IP 的退避。
    public async Task ClearAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var key = LoginSubject.Member(memberId).Key;
        await dbContext.LoginThrottles.Where(row => row.AccountKey == key).ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.FailedCount, 0).SetProperty(row => row.DisabledAt, (DateTimeOffset?)null).SetProperty(row => row.SecondFactorFailures, 0),
            cancellationToken);
        await dbContext.LoginBackoffs.Where(row => row.AccountKey == key).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<bool?> AttemptAsync(
        LoginSubject subject, bool secondFactor, string? recordMethod, string failureReason,
        Func<Task<bool>>? stillValid, Func<Task<bool>> verify, bool resetOnSuccess, CancellationToken cancellationToken,
        Func<string?>? failureReasonOverride = null)
    {
        var key = subject.Key;
        var ip = this.CurrentIp();
        var disabled = false;
        var retryAfter = TimeSpan.Zero;
        var reason = failureReason;
        var rejected = false;

        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            var throttle = await this.LockAsync(key, cancellationToken);
            var now = this.Now();
            if (stillValid is not null && !await stillValid())
            {
                return null;
            }

            var backoff = await dbContext.LoginBackoffs.AsNoTracking().SingleOrDefaultAsync(row => row.AccountKey == key && row.Ip == ip, cancellationToken);
            if (secondFactor ? Suspended(throttle) : throttle.DisabledAt is not null)
            {
                (rejected, disabled, reason) = (true, true, LoginFailureReasons.PasswordDisabled);
            }
            else if (await this.ClampBackoffAsync(backoff, now, cancellationToken) is var remaining && remaining > TimeSpan.Zero)
            {
                (rejected, retryAfter, reason) = (true, remaining, LoginFailureReasons.Backoff);
                // 重定的放行時間要留下；這條路徑沒呼叫 verify，除了帳號鎖定列（值不變）沒有其他寫入。
                await transaction.CommitAsync(cancellationToken);
            }
            else if (await verify())
            {
                if (resetOnSuccess)
                {
                    await this.ResetCountersAsync(key, ip, cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            else
            {
                var count = backoff is null ? 1 : LoginBackoffPolicy.NextCount(backoff.FailedCount, backoff.LastFailureAt, now);
                retryAfter = LoginBackoffPolicy.Delay(count);
                var retryAt = now + retryAfter;
                await dbContext.Database.ExecuteSqlAsync(
                    $"""
                     insert into login_backoffs (account_key, ip, failed_count, last_failure_at, retry_at) values ({key}, {ip}, {count}, {now}, {retryAt})
                     on conflict (account_key, ip) do update set failed_count = excluded.failed_count, last_failure_at = excluded.last_failure_at, retry_at = excluded.retry_at
                     """,
                    cancellationToken);
                disabled = await this.CountFailureAsync(subject, throttle, secondFactor, now, cancellationToken);
                if (!disabled && failureReasonOverride?.Invoke() is { } overrideReason)
                {
                    reason = overrideReason;
                }
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (recordMethod is not null && subject.MemberId is { } memberId)
        {
            await loginAttemptRecorder.RecordAsync(memberId, reason, null, cancellationToken, recordMethod);
        }
        else if (subject.MemberId is { } auditedMemberId)
        {
            // 敏感操作的第二因子錯誤不進登入紀錄，但仍要稽核（#113）。
            await audit.LoginFailedAsync(auditedMemberId, reason, PasswordReentryGuard.ReentryMethod, cancellationToken);
        }

        if (disabled)
        {
            throw new PasswordLoginDisabledException();
        }

        if (rejected)
        {
            throw new LoginBackoffException(Seconds(retryAfter));
        }

        // 造成等待的這次失敗維持原本的回應，由 LoginGuardFilter 補上剩餘秒數。
        if (retryAfter > TimeSpan.Zero && httpContextAccessor.HttpContext is { } httpContext)
        {
            httpContext.Items[RetryAfterItem] = Seconds(retryAfter);
        }

        return false;
    }

    // 回傳還要等多久（<= 0 即放行）。時鐘回撥後需重定放行時間時一併寫入：只改早、不算失敗；
    // 次數已變（期間有新的失敗）或已歸零則不寫。
    private async Task<TimeSpan> ClampBackoffAsync(LoginBackoff? backoff, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (backoff is null)
        {
            return TimeSpan.Zero;
        }

        var retryAt = LoginBackoffPolicy.EffectiveRetryAt(backoff.RetryAt, backoff.FailedCount, now);
        if (retryAt > now && retryAt < backoff.RetryAt)
        {
            await dbContext.LoginBackoffs
                .Where(row => row.AccountKey == backoff.AccountKey && row.Ip == backoff.Ip && row.FailedCount == backoff.FailedCount && row.RetryAt > retryAt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.RetryAt, retryAt), cancellationToken);
        }

        return retryAt - now;
    }

    // 回傳 true 代表這次失敗讓密碼登入停用，或讓停用中的第二步暫停。
    private async Task<bool> CountFailureAsync(LoginSubject subject, LoginThrottle throttle, bool secondFactor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var failed = throttle.FailedCount;
        var secondFactorFailures = throttle.SecondFactorFailures;
        var disabledAt = throttle.DisabledAt;
        var disabledNow = false;
        var suspendedNow = false;
        if (disabledAt is null)
        {
            failed++;
            disabledNow = failed >= LoginBackoffPolicy.DisableThreshold;
            disabledAt = disabledNow ? now : null;
        }
        else if (secondFactor)
        {
            suspendedNow = ++secondFactorFailures >= LoginBackoffPolicy.SecondFactorSuspendThreshold;
        }

        await dbContext.LoginThrottles.Where(row => row.AccountKey == subject.Key).ExecuteUpdateAsync(
            setters => setters
                .SetProperty(row => row.FailedCount, failed)
                .SetProperty(row => row.DisabledAt, disabledAt)
                .SetProperty(row => row.SecondFactorFailures, secondFactorFailures)
                .SetProperty(row => row.LastFailureAt, now),
            cancellationToken);

        if (subject.MemberId is { } memberId && (disabledNow || suspendedNow))
        {
            await dbContext.VerificationTokens
                .Where(token => token.MemberId == memberId && token.Purpose == VerificationTokenPurpose.TwoFactorChallenge && token.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);
            if (disabledNow)
            {
                var info = await dbContext.Members
                    .Where(member => member.Id == memberId)
                    .Select(member => new { member.Email, member.AuthSource })
                    .SingleAsync(cancellationToken);
                var recoveryInstruction = info.AuthSource == AuthSources.Ldap
                    ? "請洽管理員重設密碼後恢復。"
                    : "請使用「忘記密碼」重設密碼後恢復。";
                dbContext.OutboxMessages.Add(new OutboxMessage
                {
                    Id = Guid.NewGuid(),
                    ToEmail = info.Email,
                    Subject = DisabledSubject,
                    Body = $"您的帳號累計 {LoginBackoffPolicy.DisableThreshold} 次驗證失敗，密碼登入已停用。{recoveryInstruction}"
                        + "若這些嘗試不是您本人操作，代表有人正在猜測您的密碼，重設時請使用沒有在其他網站用過的密碼。",
                    CreatedAt = now,
                    MaxRetries = OutboxMessage.NotificationMaxRetries,
                });
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        return disabledNow || suspendedNow;
    }

    // 一句完成「沒有就建立」與列鎖：不存在的帳號第一次失敗時也有列可鎖。
    private async Task<LoginThrottle> LockAsync(string key, CancellationToken cancellationToken)
    {
        var now = this.Now();
        var rows = await dbContext.LoginThrottles.FromSql(
            $"""
             insert into login_throttles (account_key, failed_count, second_factor_failures, last_failure_at) values ({key}, 0, 0, {now})
             on conflict (account_key) do update set account_key = excluded.account_key
             returning *
             """).AsNoTracking().ToListAsync(cancellationToken);
        return rows[0];
    }

    private async Task ResetCountersAsync(string key, string ip, CancellationToken cancellationToken)
    {
        await dbContext.LoginThrottles.Where(row => row.AccountKey == key && row.FailedCount > 0)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.FailedCount, 0), cancellationToken);
        await dbContext.LoginBackoffs.Where(row => row.AccountKey == key && row.Ip == ip).ExecuteDeleteAsync(cancellationToken);
    }

    private static bool Suspended(LoginThrottle throttle) =>
        throttle.DisabledAt is not null && throttle.SecondFactorFailures >= LoginBackoffPolicy.SecondFactorSuspendThreshold;

    private static int Seconds(TimeSpan remaining) => (int)Math.Ceiling(remaining.TotalSeconds);

    // 來源 IP 取受信任反向代理解析後的連線來源（與限流相同），絕不直接讀轉送標頭。
    private string CurrentIp() => LoginBackoffPolicy.IpKey(httpContextAccessor.HttpContext?.Connection.RemoteIpAddress);

    // 截到資料庫的精度（微秒），避免往返後剩餘秒數進位多一秒。
    private DateTimeOffset Now()
    {
        var now = timeProvider.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
