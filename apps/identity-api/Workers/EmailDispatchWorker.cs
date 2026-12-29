using System.Net.Sockets;
using IdentityApi.Email;
using IdentityApi.Infrastructure.Persistence;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Workers;

public class EmailDispatchWorker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<EmailDispatchWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await this.DispatchPendingMessagesAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "派發信件失敗，下個週期重試");
            }

            await Task.Delay(PollInterval, timeProvider, stoppingToken);
        }
    }

    private async Task DispatchPendingMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var emailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

        var now = timeProvider.GetUtcNow();
        var pendingMessages = await dbContext.OutboxMessages
            .Where(message => message.ProcessedAt == null && message.RetryCount < message.MaxRetries && message.AttemptCount < message.MaxRetries)
            // 時效類（上限較小）先寄，避免長時間重試中的通知信擋住驗證碼
            .OrderBy(message => message.MaxRetries).ThenBy(message => message.CreatedAt)
            .ToListAsync(cancellationToken);

        foreach (var message in pendingMessages)
        {
            if (IdentityApi.Domain.ReservedEmailDomains.IsVoidInvalid(message.ToEmail))
            {
                message.ProcessedAt = now;
                message.ErrorMessage = null;
                await dbContext.SaveChangesAsync(cancellationToken);
                continue;
            }

            if (message.LastAttemptAt is not null && message.LastAttemptAt + Backoff(Math.Max(message.RetryCount, message.AttemptCount)) > now)
            {
                continue;
            }

            // 寄信前先持久化嘗試次數與時間，避免寄出後寫回持續失敗時每 5 秒重寄
            message.LastAttemptAt = now;
            message.AttemptCount++;
            await dbContext.SaveChangesAsync(cancellationToken);

            try
            {
                await emailSender.SendAsync(message.ToEmail, message.Subject, message.Body, message.FromName, cancellationToken, message.Id);
                message.ProcessedAt = now;
                message.ErrorMessage = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 停機取消不消耗寄送額度，退回 AttemptCount 並保留 LastAttemptAt
                if (message.AttemptCount > 0)
                {
                    message.AttemptCount--;
                }

                await dbContext.SaveChangesAsync(CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                message.RetryCount++;
                // 例外原文可能含收件人地址：資料庫與日誌都只留型別與狀態碼
                var smtp = ex as SmtpCommandException;
                message.ErrorMessage = smtp is null ? ex.GetType().Name : $"{ex.GetType().Name} ({smtp.StatusCode}/{smtp.ErrorCode})";
                logger.LogError("派發信件（MessageId: {MessageId}）失敗（{ExceptionType}，SmtpStatusCode: {SmtpStatusCode}，SmtpErrorCode: {SmtpErrorCode}，SocketErrorCode: {SocketErrorCode}，InnerExceptionType: {InnerExceptionType}），第 {RetryCount} 次重試",
                    message.Id, ex.GetType().Name, smtp?.StatusCode, smtp?.ErrorCode, (ex as SocketException)?.SocketErrorCode, ex.InnerException?.GetType().Name, message.RetryCount);
            }

            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static TimeSpan Backoff(int attempts)
    {
        return TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempts), TimeSpan.FromHours(1).TotalSeconds));
    }
}
