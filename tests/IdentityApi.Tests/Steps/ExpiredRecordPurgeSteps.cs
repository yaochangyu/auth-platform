using IdentityApi.Handlers;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using IdentityApi.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class IdentityEditSteps
{
    // 各 Feature 共用資料庫：清除作業會刪掉「早於時鐘」的所有過期列。這裡用一個獨立、退回 40 天前的假時鐘，
    // 只會碰到本情境自己種的資料，不會誤刪其他情境（假時鐘都從現在起算）正在使用的驗證碼或信任裝置。
    private Microsoft.Extensions.Time.Testing.FakeTimeProvider? _purgeClock;

    private Microsoft.Extensions.Time.Testing.FakeTimeProvider PurgeClock => this._purgeClock ??= new(DateTimeOffset.UtcNow.AddDays(-40));

    private async Task<Guid> PurgeMemberIdAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.AsNoTracking().Where(member => member.Email == this.A(email)).Select(member => member.Id).SingleAsync();
    }

    private async Task PurgeAddDevicesAsync(string email, params int[] expiresInDays)
    {
        var memberId = await this.PurgeMemberIdAsync(email);
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        foreach (var days in expiresInDays)
        {
            db.TrustedDevices.Add(new TrustedDevice { Id = Guid.NewGuid(), MemberId = memberId, TokenHash = Guid.NewGuid().ToString("N"), CreatedAt = now.AddDays(-30), ExpiresAt = now.AddDays(days) });
        }

        await db.SaveChangesAsync();
    }

    [Given("^會員 \"([^\"]*)\" 有一筆已過期 1 天的信任裝置與一筆還有 10 天才過期的信任裝置$")]
    public Task PurgeGiven兩筆(string email) => this.PurgeAddDevicesAsync(email, -1, 10);

    [Given("^會員 \"([^\"]*)\" 有一筆已過期 1 天的信任裝置$")]
    public Task PurgeGiven一筆過期(string email) => this.PurgeAddDevicesAsync(email, -1);

    private async Task PurgeAddOtpAsync(string email, int expiresInDays, bool used)
    {
        var memberId = await this.PurgeMemberIdAsync(email);
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.EmailOtps.Add(new EmailOtp { MemberId = memberId, CodeHash = Guid.NewGuid().ToString("N"), SentAt = now.AddMinutes(-5), ExpiresAt = now.AddDays(expiresInDays), UsedAt = used ? now.AddMinutes(-4) : null });
        await db.SaveChangesAsync();
    }

    [Given("^會員 \"([^\"]*)\" 有一筆已過期 1 天的 Email 驗證碼$")]
    public Task PurgeGiven過期驗證碼(string email) => this.PurgeAddOtpAsync(email, -1, false);

    [Given("^會員 \"([^\"]*)\" 有一筆已使用且已過期 1 天的 Email 驗證碼$")]
    public Task PurgeGiven已使用過期驗證碼(string email) => this.PurgeAddOtpAsync(email, -1, true);

    [Given("^會員 \"([^\"]*)\" 有一筆已使用但還有 10 天才過期的 Email 驗證碼$")]
    public Task PurgeGiven已使用有效驗證碼(string email) => this.PurgeAddOtpAsync(email, 10, true);

    [Given("^有一筆 3 天前建立的簡訊驗證碼與一筆 1 天前建立的簡訊驗證碼，手機為 \"([^\"]*)\"$")]
    public async Task PurgeGiven簡訊驗證碼(string phone)
    {
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        foreach (var days in new[] { 3, 1 })
        {
            db.SmsOtps.Add(new SmsOtp { Id = Guid.NewGuid(), PhoneNumber = this.P(phone), CodeHash = "x", Purpose = SmsOtpPurpose.PhoneVerification, ExpiresAt = now.AddDays(-days).AddMinutes(5), CreatedAt = now.AddDays(-days) });
        }

        await db.SaveChangesAsync();
    }

    [Then("^手機 \"([^\"]*)\" 應剩 (\\d+) 筆簡訊驗證碼$")]
    public async Task PurgeThen簡訊驗證碼筆數(string phone, int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var number = this.P(phone);
        Assert.Equal(count, await db.SmsOtps.CountAsync(otp => otp.PhoneNumber == number));
    }

    private readonly List<string> _cooldownKeys = [];

    [Given("^有一筆 2 天前與一筆 1 小時前的忘記密碼冷卻紀錄，Email 為 \"([^\"]*)\"$")]
    public async Task PurgeGiven冷卻紀錄(string email)
    {
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        foreach (var (prefix, age) in new[] { ("old-", TimeSpan.FromDays(2)), ("new-", TimeSpan.FromHours(1)) })
        {
            var key = ForgotPasswordHandler.HashEmail(prefix + email);
            this._cooldownKeys.Add(key);
            db.PasswordResetCooldowns.Add(new PasswordResetCooldown { EmailHash = key, RequestedAt = now - age });
        }

        await db.SaveChangesAsync();
    }

    [Then("^Email \"([^\"]*)\" 應只剩 1 小時前的那筆忘記密碼冷卻紀錄$")]
    public async Task PurgeThen冷卻紀錄(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var remaining = await db.PasswordResetCooldowns
            .Where(cooldown => this._cooldownKeys.Contains(cooldown.EmailHash))
            .Select(cooldown => cooldown.EmailHash)
            .ToListAsync();
        Assert.Equal([ForgotPasswordHandler.HashEmail("new-" + email)], remaining);
    }

    private readonly List<string> _regCooldownKeys = [];

    [Given("^有一筆過期 8 天的註冊驗證權杖與一筆過期 2 天的註冊驗證權杖，Email 為 \"([^\"]*)\"$")]
    public async Task PurgeGiven註冊驗證權杖(string email)
    {
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        foreach (var expiredDays in new[] { 8, 2 })
        {
            db.RegistrationTokens.Add(new RegistrationToken
            {
                Id = Guid.NewGuid(),
                Email = email,
                TokenHash = Guid.NewGuid().ToString("N"),
                ExpiresAt = now.AddDays(-expiredDays),
                CreatedAt = now.AddDays(-expiredDays - 1),
            });
        }

        await db.SaveChangesAsync();
    }

    [Then("^Email \"([^\"]*)\" 應只剩 1 筆過期 2 天的註冊驗證權杖$")]
    public async Task PurgeThen註冊驗證權杖(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await db.RegistrationTokens.CountAsync(t => t.Email == email));
    }

    [Given("^有一筆 2 天前與一筆 1 小時前的註冊冷卻紀錄，Email 為 \"([^\"]*)\"$")]
    public async Task PurgeGiven註冊冷卻紀錄(string email)
    {
        var now = this.PurgeClock.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        foreach (var (prefix, age) in new[] { ("old-", TimeSpan.FromDays(2)), ("new-", TimeSpan.FromHours(1)) })
        {
            var key = ForgotPasswordHandler.HashEmail(prefix + email);
            this._regCooldownKeys.Add(key);
            db.RegistrationCooldowns.Add(new RegistrationCooldown { EmailHash = key, RequestedAt = now - age });
        }

        await db.SaveChangesAsync();
    }

    [Then("^Email \"([^\"]*)\" 應只剩 1 小時前的那筆註冊冷卻紀錄$")]
    public async Task PurgeThen註冊冷卻紀錄(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var remaining = await db.RegistrationCooldowns
            .Where(cooldown => this._regCooldownKeys.Contains(cooldown.EmailHash))
            .Select(cooldown => cooldown.EmailHash)
            .ToListAsync();
        Assert.Equal([ForgotPasswordHandler.HashEmail("new-" + email)], remaining);
    }

    private async Task<int> PurgeOldCooldownsRemainAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var cutoff = this.PurgeClock.GetUtcNow() - ExpiredRecordPurgeWorker.PasswordResetCooldownRetention;
        return await db.PasswordResetCooldowns.CountAsync(cooldown => this._cooldownKeys.Contains(cooldown.EmailHash) && cooldown.RequestedAt < cutoff);
    }

    private async Task<int> PurgeOldRegistrationRowsRemainAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tokenCutoff = this.PurgeClock.GetUtcNow() - ExpiredRecordPurgeWorker.RegistrationTokenRetention;
        var cooldownCutoff = this.PurgeClock.GetUtcNow() - ExpiredRecordPurgeWorker.PasswordResetCooldownRetention;
        return await db.RegistrationTokens.CountAsync(t => t.Email == "purge-reg@example.com" && t.ExpiresAt < tokenCutoff)
            + await db.RegistrationCooldowns.CountAsync(c => this._regCooldownKeys.Contains(c.EmailHash) && c.RequestedAt < cooldownCutoff);
    }

    [When("^過期資料清除作業的排程時間到來$")]
    public async Task PurgeWhen排程到來()
    {
        // 測試 factory 預設不啟動清除 Worker（各 Feature 共用資料庫，別的情境推進假時鐘會讓它誤刪不屬於自己的資料）；
        // 這裡手動啟動一個，使用本情境的假時鐘：Worker 先登記等待、時鐘推進一個週期後才清除。
        var worker = new ExpiredRecordPurgeWorker(
            testBase.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            this.PurgeClock,
            testBase.Factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ExpiredRecordPurgeWorker>>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            // 背景作業可能還沒登記好等待就先被推進時鐘，所以推進後輪詢「本情境已過期的資料是否已清掉」。
            for (var cycle = 0; cycle < 30; cycle++)
            {
                this.PurgeClock.Advance(ExpiredRecordPurgeWorker.Interval + TimeSpan.FromMinutes(1));
                await Task.Delay(100);
                if (await this.PurgeExpiredRowsRemainAsync() == 0 && await this.PurgeOldSmsRemainAsync() == 0
                    && await this.PurgeOldCooldownsRemainAsync() == 0 && await this.PurgeStaleLoginRowsRemainAsync() == 0
                    && await this.PurgeOldRegistrationRowsRemainAsync() == 0)
                {
                    await Task.Delay(500);
                    break;
                }
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private async Task<int> PurgeStaleLoginRowsRemainAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = this.PurgeClock.GetUtcNow();
        var throttleCutoff = now - IdentityApi.Domain.LoginBackoffPolicy.UnknownAccountRetention;
        var backoffCutoff = now - IdentityApi.Domain.LoginBackoffPolicy.IdleReset - ExpiredRecordPurgeWorker.Interval;
        return await db.LoginThrottles.CountAsync(row => row.AccountKey.StartsWith("u:") && row.DisabledAt == null && row.LastFailureAt < throttleCutoff)
            + await db.LoginBackoffs.CountAsync(row => row.LastFailureAt < backoffCutoff);
    }

    private async Task<int> PurgeOldSmsRemainAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var cutoff = this.PurgeClock.GetUtcNow() - ExpiredRecordPurgeWorker.SmsOtpRetention;
        return await db.SmsOtps.CountAsync(otp => otp.CreatedAt < cutoff);
    }

    private async Task<int> PurgeExpiredRowsRemainAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = this.PurgeClock.GetUtcNow();
        return await db.TrustedDevices.CountAsync(device => device.ExpiresAt < now && device.CreatedAt < now.AddDays(-29))
            + await db.EmailOtps.CountAsync(otp => otp.ExpiresAt < now && otp.SentAt < now)
            + await db.SocialSignupTickets.CountAsync(ticket => this._purgeSignupTicketIds.Contains(ticket.Id) && ticket.ExpiresAt < now)
            + await db.SocialCallbackTickets.CountAsync(ticket => this._purgeCallbackTicketIds.Contains(ticket.Id) && (ticket.ExpiresAt < now || ticket.ConsumedAt != null));
    }

    private readonly List<Guid> _purgeSignupTicketIds = [];
    private Guid? _validSignupTicketId;

    [Given("^有一筆已過期 1 小時的社群補填票證與一筆還有 1 小時才過期的社群補填票證$")]
    public async Task PurgeGiven社群補填票證()
    {
        var now = this.PurgeClock.GetUtcNow();
        var expiredId = Guid.NewGuid();
        var validId = Guid.NewGuid();
        this._validSignupTicketId = validId;
        this._purgeSignupTicketIds.AddRange([expiredId, validId]);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.SocialSignupTickets.AddRange(
            new SocialSignupTicket
            {
                Id = expiredId,
                NonceHash = Guid.NewGuid().ToString("N"),
                Provider = "google",
                Subject = $"purge-signup-expired-{expiredId:N}",
                ExpiresAt = now.AddHours(-1),
            },
            new SocialSignupTicket
            {
                Id = validId,
                NonceHash = Guid.NewGuid().ToString("N"),
                Provider = "google",
                Subject = $"purge-signup-valid-{validId:N}",
                ExpiresAt = now.AddDays(10),
            });
        await db.SaveChangesAsync();
    }

    [Then("^應只剩 1 筆未過期的社群補填票證$")]
    public async Task PurgeThen社群補填票證保留()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var remaining = await db.SocialSignupTickets
            .Where(t => this._purgeSignupTicketIds.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync();
        Assert.Equal([this._validSignupTicketId!.Value], remaining);
    }

    private readonly List<Guid> _purgeCallbackTicketIds = [];
    private Guid? _boundaryCallbackTicketId;
    private Guid? _expiredCallbackTicketId;
    private int _logCountBefore;

    [Given("^有一筆剛好在 1 小時後到期的社群回呼票證$")]
    public async Task PurgeGiven恰好到期票證()
    {
        // 先清掉共用資料庫中其他情境留下的已核銷票證，避免干擾 0 筆清除的日誌斷言。
        await this.PurgeWhen恰好到來();
        this._logCountBefore = testBase.Factory.Logs.Count;

        var now = this.PurgeClock.GetUtcNow();
        var id = Guid.NewGuid();
        this._boundaryCallbackTicketId = id;
        this._purgeCallbackTicketIds.Add(id);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.SocialCallbackTickets.Add(new SocialCallbackTicket
        {
            Id = id,
            TokenHash = Guid.NewGuid().ToString("N"),
            Provider = "apple",
            Subject = $"purge-boundary-{id:N}",
            CreatedAt = now,
            ExpiresAt = now + ExpiredRecordPurgeWorker.Interval,
        });
        await db.SaveChangesAsync();
    }

    [Given("^有一筆已過期 1 小時的社群回呼票證$")]
    public async Task PurgeGiven已過期票證()
    {
        var now = this.PurgeClock.GetUtcNow();
        var id = Guid.NewGuid();
        this._expiredCallbackTicketId = id;
        this._purgeCallbackTicketIds.Add(id);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.SocialCallbackTickets.Add(new SocialCallbackTicket
        {
            Id = id,
            TokenHash = Guid.NewGuid().ToString("N"),
            Provider = "apple",
            Subject = $"purge-expired-{id:N}",
            CreatedAt = now.AddHours(-2),
            ExpiresAt = now.AddHours(-1),
        });
        await db.SaveChangesAsync();
    }

    [When("^過期資料清除作業的排程時間恰好到來$")]
    public async Task PurgeWhen恰好到來()
    {
        var worker = new ExpiredRecordPurgeWorker(
            testBase.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            this.PurgeClock,
            testBase.Factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ExpiredRecordPurgeWorker>>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(50);
            this.PurgeClock.Advance(ExpiredRecordPurgeWorker.Interval);
            await Task.Delay(500);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Then("^該筆社群回呼票證應仍保留$")]
    public async Task PurgeThen邊界票證保留()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.SocialCallbackTickets.AnyAsync(t => t.Id == this._boundaryCallbackTicketId));
    }

    [Then("^已過期的社群回呼票證應已清除$")]
    public async Task PurgeThen過期票證已清除()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.SocialCallbackTickets.AnyAsync(t => t.Id == this._expiredCallbackTicketId));
    }

    [Then("^清除作業日誌應包含 \"([^\"]*)\"$")]
    public void PurgeThen日誌包含(string fragment)
    {
        var logs = testBase.Factory.Logs.Skip(this._logCountBefore).ToList();
        var summary = string.Join(" | ", logs.Where(e => e.ContainsText("已清除")).Select(e => e.Message));
        Assert.True(logs.Any(entry => entry.ContainsText(fragment)), $"未找到「{fragment}」，實際已清除日誌：{summary}");
    }

    [Then("^清除作業日誌不應包含 \"([^\"]*)\"$")]
    public void PurgeThen日誌不含(string fragment)
    {
        Assert.DoesNotContain(testBase.Factory.Logs.Skip(this._logCountBefore), entry => entry.ContainsText(fragment));
    }

    [Then("^會員 \"([^\"]*)\" 應剩 (\\d+) 筆信任裝置$")]
    public async Task PurgeThen裝置筆數(string email, int count)
    {
        var memberId = await this.PurgeMemberIdAsync(email);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.TrustedDevices.CountAsync(device => device.MemberId == memberId));
    }

    [Then("^會員 \"([^\"]*)\" 應剩 (\\d+) 筆 Email 驗證碼$")]
    public async Task PurgeThen驗證碼筆數(string email, int count)
    {
        var memberId = await this.PurgeMemberIdAsync(email);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.EmailOtps.CountAsync(otp => otp.MemberId == memberId));
    }
}
