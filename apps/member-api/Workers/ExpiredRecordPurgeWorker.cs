using MemberApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Workers;

// 每小時清除已過期的信任裝置記錄與 Email 二階段驗證碼。先等待再清除：啟動當下不清，也讓測試能以假時鐘推進一個週期觸發。
// 只刪「已過期」的資料：有效期內的列（含已使用但未過期的驗證碼，它的 SentAt 還用來做 1 分鐘發送間隔）都不能動。
public class ExpiredRecordPurgeWorker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<ExpiredRecordPurgeWorker> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(Interval, timeProvider, stoppingToken);
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
                var now = timeProvider.GetUtcNow();
                var devices = await dbContext.TrustedDevices.Where(device => device.ExpiresAt < now).ExecuteDeleteAsync(stoppingToken);
                var otps = await dbContext.EmailOtps.Where(otp => otp.ExpiresAt < now).ExecuteDeleteAsync(stoppingToken);
                if (devices + otps > 0)
                {
                    logger.LogInformation("已清除 {Devices} 筆過期的信任裝置與 {Otps} 筆過期的 Email 驗證碼", devices, otps);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "清除過期資料失敗，下個週期重試");
            }
        }
    }
}
