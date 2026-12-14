using IdentityApi.Domain;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Workers;

// 每小時清除超過 90 天的登入紀錄。先等待再清除：啟動當下不清，也讓測試能以假時鐘推進一個週期觸發。
public class LoginAttemptPurgeWorker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<LoginAttemptPurgeWorker> logger)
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
                var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                var cutoff = timeProvider.GetUtcNow() - LoginAttemptPolicy.Retention;
                var deleted = await dbContext.LoginAttempts.Where(attempt => attempt.OccurredAt < cutoff).ExecuteDeleteAsync(stoppingToken);
                if (deleted > 0)
                {
                    logger.LogInformation("已清除 {Count} 筆超過保留期限的登入紀錄", deleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "清除登入紀錄失敗，下個週期重試");
            }
        }
    }
}
