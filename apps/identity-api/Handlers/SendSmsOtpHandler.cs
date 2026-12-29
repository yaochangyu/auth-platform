using IdentityApi.Contracts;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Sms;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum SendSmsOtpOutcome
{
    Success,
    RateLimited,
    CapacityExceeded,
    Busy,
    Failed,
}

public sealed class SmsOtpLockGate(IConfiguration configuration) : IDisposable
{
    public SemaphoreSlim Semaphore { get; } = new(Math.Max(1, configuration.GetValue("Sms:MaxConcurrentLockWaiters", 10)));

    public void Dispose() => this.Semaphore.Dispose();
}

public record SendSmsOtpResult(SendSmsOtpOutcome Outcome, string? Message = null, int RetryAfterSeconds = 60);

public class SendSmsOtpHandler(
    ISmsOtpService smsOtpService,
    ISmsSender smsSender,
    IdentityApiDbContext dbContext,
    SmsOtpLockGate lockGate,
    TimeProvider timeProvider,
    IConfiguration configuration,
    ILogger<SendSmsOtpHandler> logger)
{
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(60);

    public async Task<SendSmsOtpResult> HandleAsync(SendSmsOtpRequest request, string? requestIp, Guid? memberId, CancellationToken cancellationToken)
    {
        var waitTimeout = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Sms:LockWaitTimeoutSeconds", 2)));
        if (!await lockGate.Semaphore.WaitAsync(waitTimeout, cancellationToken))
        {
            logger.LogWarning("簡訊發送同時等鎖上限已滿，回傳 503 sms-busy");
            return new SendSmsOtpResult(SendSmsOtpOutcome.Busy, RetryAfterSeconds: 5);
        }

        var holdingGate = true;
        try
        {
            // 冷卻／額度檢查與寫入必須不可分割（#129）：全站一把鎖，並行請求在此排隊（#133：設等鎖逾時避免耗盡連線）。
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var lockTimeoutValue = $"{(int)Math.Ceiling(waitTimeout.TotalMilliseconds)}ms";
            await dbContext.Database.ExecuteSqlAsync($"select set_config('lock_timeout', {lockTimeoutValue}, true)", cancellationToken);
            try
            {
                await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('sms-otp-quota'))", cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                logger.LogWarning("簡訊發送等鎖逾時，回傳 503 sms-busy");
                return new SendSmsOtpResult(SendSmsOtpOutcome.Busy, RetryAfterSeconds: 5);
            }

            // 取得鎖之後才取時間，排隊等待的時間才會算進冷卻、額度與 Retry-After。
            var now = timeProvider.GetUtcNow();

            // 查詢該手機與該用途最新一筆 OTP 是否仍在 60 秒冷卻期內
            var latestOtp = await dbContext.SmsOtps
                .Where(x => x.PhoneNumber == request.PhoneNumber && x.Purpose == request.Purpose)
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestOtp is not null && now - latestOtp.CreatedAt < CooldownDuration)
            {
                var remainingSeconds = (int)Math.Ceiling((CooldownDuration - (now - latestOtp.CreatedAt)).TotalSeconds);
                return new SendSmsOtpResult(SendSmsOtpOutcome.RateLimited, RetryAfterSeconds: Math.Max(1, remainingSeconds));
            }

            // 簡訊轟炸防護：每支手機每小時／每日、每個來源 IP 每日的發送額度（失敗的也算，因為紀錄在送出前已建立）。
            var phoneQuota = await this.QuotaExceededAsync(x => x.PhoneNumber == request.PhoneNumber, TimeSpan.FromHours(1), configuration.GetValue("Sms:HourlyLimitPerPhone", 3), now, cancellationToken)
                ?? await this.QuotaExceededAsync(x => x.PhoneNumber == request.PhoneNumber, TimeSpan.FromDays(1), configuration.GetValue("Sms:DailyLimitPerPhone", 10), now, cancellationToken)
                ?? (requestIp is null ? null : await this.QuotaExceededAsync(x => x.RequestIp == requestIp, TimeSpan.FromDays(1), configuration.GetValue("Sms:DailyLimitPerIp", 20), now, cancellationToken));
            phoneQuota ??= memberId is null ? null : await this.QuotaExceededAsync(x => x.RequestMemberId == memberId, TimeSpan.FromDays(1), configuration.GetValue("Sms:DailyLimitPerMember", 10), now, cancellationToken);
            if (phoneQuota is { } retryAfter)
            {
                return new SendSmsOtpResult(SendSmsOtpOutcome.RateLimited, RetryAfterSeconds: retryAfter);
            }

            // 全域每日上限：擋分散來源（殭屍網路）造成的簡訊費用暴衝。回 503 並留警告日誌，供維運察覺。
            var globalLimit = configuration.GetValue("Sms:GlobalDailyLimit", 5000);
            var sinceGlobal = now - TimeSpan.FromDays(1);
            var globalRecent = await dbContext.SmsOtps.Where(x => x.CreatedAt > sinceGlobal).OrderBy(x => x.CreatedAt).Select(x => x.CreatedAt).Take(globalLimit).ToListAsync(cancellationToken);
            if (globalRecent.Count >= globalLimit)
            {
                logger.LogWarning("簡訊全域每日發送上限 {Limit} 已達，暫停發送", globalLimit);
                return new SendSmsOtpResult(SendSmsOtpOutcome.CapacityExceeded, RetryAfterSeconds: Math.Max(1, (int)Math.Ceiling((globalRecent[0] + TimeSpan.FromDays(1) - now).TotalSeconds)));
            }

            var otpResult = await smsOtpService.GenerateOtpAsync(request.PhoneNumber, request.Purpose, cancellationToken, requestIp, memberId);

            // 提交（釋放鎖）並歸還等鎖名額後才呼叫簡訊供應商，不可持鎖或占名額等待外部服務。
            await transaction.CommitAsync(cancellationToken);
            lockGate.Semaphore.Release();
            holdingGate = false;

            var smsMessage = $"【1111平台】您的驗證碼為 {otpResult.Code}，有效時間 5 分鐘，請勿提供他人。";
            try
            {
                await smsSender.SendAsync(request.PhoneNumber, smsMessage, cancellationToken);
            }
            catch (Exception ex) when (ex is Sms.SmsDeliveryException or HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // 只記零個資的診斷欄位，不記例外物件與訊息
                logger.LogError("簡訊發送失敗（ExceptionType: {ExceptionType}，GatewayStatusCode: {GatewayStatusCode}，HttpStatusCode: {HttpStatusCode}，HttpRequestError: {HttpRequestError}，InnerExceptionType: {InnerExceptionType}）",
                    ex.GetType().Name,
                    (ex as Sms.SmsDeliveryException)?.GatewayStatusCode,
                    (ex as HttpRequestException)?.StatusCode,
                    (ex as HttpRequestException)?.HttpRequestError,
                    ex.InnerException?.GetType().Name);
                return new SendSmsOtpResult(SendSmsOtpOutcome.Failed);
            }

            return new SendSmsOtpResult(SendSmsOtpOutcome.Success, "驗證碼已發送至指定手機號碼，請於 5 分鐘內完成驗證。", (int)CooldownDuration.TotalSeconds);
        }
        finally
        {
            if (holdingGate)
            {
                lockGate.Semaphore.Release();
            }
        }
    }

    // 回傳 null 表示未超額；超額則回傳最早一筆額度釋出前要等的秒數。
    private async Task<int?> QuotaExceededAsync(System.Linq.Expressions.Expression<Func<Entities.SmsOtp, bool>> scope, TimeSpan window, int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - window;
        var recent = await dbContext.SmsOtps.Where(scope).Where(x => x.CreatedAt > since)
            .OrderBy(x => x.CreatedAt).Select(x => x.CreatedAt).ToListAsync(cancellationToken);
        if (recent.Count < limit)
        {
            return null;
        }

        // 第 (count - limit + 1) 早的那筆離開視窗時，才會再有名額。
        var releasesAt = recent[recent.Count - limit] + window;
        return Math.Max(1, (int)Math.Ceiling((releasesAt - now).TotalSeconds));
    }
}
