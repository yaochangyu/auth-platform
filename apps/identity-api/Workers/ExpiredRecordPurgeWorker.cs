using IdentityApi.Domain;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Workers;

// 每小時清除已過期的信任裝置記錄與 Email 二階段驗證碼。先等待再清除：啟動當下不清，也讓測試能以假時鐘推進一個週期觸發。
// 簡訊驗證碼（SmsOtps）保留 2 天（每日發送額度的視窗是 24 小時）後清除。
// 忘記密碼冷卻紀錄保留 1 天後清除（任意 Email 都會產生一列）。
// 只刪「已過期」的資料：有效期內的列（含已使用但未過期的驗證碼，它的 SentAt 還用來做 1 分鐘發送間隔）都不能動。
public class ExpiredRecordPurgeWorker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<ExpiredRecordPurgeWorker> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // 簡訊驗證碼要保留到超過每日發送額度（每手機、每 IP 24 小時）的視窗之後，才能清除。
    public static readonly TimeSpan SmsOtpRetention = TimeSpan.FromDays(2);

    // 冷卻只需 60 秒，保留 1 天留足多實例時鐘偏差的餘裕。
    public static readonly TimeSpan PasswordResetCooldownRetention = TimeSpan.FromDays(1);

    // 註冊權杖逾期後再保留 7 天才清除，讓晚點點信的使用者仍能看到 410 引導重寄，而非 404。
    public static readonly TimeSpan RegistrationTokenRetention = TimeSpan.FromDays(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(Interval, timeProvider, stoppingToken);
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                var now = timeProvider.GetUtcNow();
                var devices = await dbContext.TrustedDevices.Where(device => device.ExpiresAt < now).ExecuteDeleteAsync(stoppingToken);
                var otps = await dbContext.EmailOtps.Where(otp => otp.ExpiresAt < now).ExecuteDeleteAsync(stoppingToken);
                var smsCutoff = now - SmsOtpRetention;
                var smsOtps = await dbContext.SmsOtps.Where(otp => otp.CreatedAt < smsCutoff).ExecuteDeleteAsync(stoppingToken);
                var signupTickets = await dbContext.SocialSignupTickets.Where(ticket => ticket.ExpiresAt < now).ExecuteDeleteAsync(stoppingToken);
                var callbackTickets = await dbContext.SocialCallbackTickets.Where(ticket => ticket.ExpiresAt < now || ticket.ConsumedAt != null).ExecuteDeleteAsync(stoppingToken);
                var registrationTokenCutoff = now - RegistrationTokenRetention;
                var registrationTokens = await dbContext.RegistrationTokens.Where(token => token.ExpiresAt < registrationTokenCutoff).ExecuteDeleteAsync(stoppingToken);
                var cooldownCutoff = now - PasswordResetCooldownRetention;
                await dbContext.PasswordResetCooldowns.Where(cooldown => cooldown.RequestedAt < cooldownCutoff).ExecuteDeleteAsync(stoppingToken);
                await dbContext.RegistrationCooldowns.Where(cooldown => cooldown.RequestedAt < cooldownCutoff).ExecuteDeleteAsync(stoppingToken);
                var backoffCutoff = now - LoginBackoffPolicy.IdleReset;
                await dbContext.LoginBackoffs.Where(backoff => backoff.LastFailureAt <= backoffCutoff).ExecuteDeleteAsync(stoppingToken);
                // 只清不存在帳號且未停用的累計；已停用的若清掉，403 變回 401 就能分辨帳號是否存在。
                var throttleCutoff = now - LoginBackoffPolicy.UnknownAccountRetention;
                await dbContext.LoginThrottles
                    .Where(throttle => throttle.AccountKey.StartsWith("u:") && throttle.DisabledAt == null && throttle.LastFailureAt < throttleCutoff)
                    .ExecuteDeleteAsync(stoppingToken);
                if (devices + otps + smsOtps + signupTickets + callbackTickets + registrationTokens > 0)
                {
                    logger.LogInformation("已清除 {Devices} 筆過期的信任裝置、{Otps} 筆過期的 Email 驗證碼、{SmsOtps} 筆超過保留期限的簡訊驗證碼、{SignupTickets} 筆過期社群補填票證、{CallbackTickets} 筆過期社群回呼票證與 {RegistrationTokens} 筆過期的註冊驗證權杖", devices, otps, smsOtps, signupTickets, callbackTickets, registrationTokens);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "清除過期資料失敗，下個週期重試");
            }
        }
    }
}
