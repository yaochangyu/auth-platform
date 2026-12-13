namespace AdminApi.Email;

public class LoggingApplicationReviewEmailSender(ILogger<LoggingApplicationReviewEmailSender> logger) : IApplicationReviewEmailSender
{
    public Task SendApprovedAsync(
        string toEmail,
        string applicationName,
        string clientId,
        string? reviewComment,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("模擬寄送核准通知信至 {ToEmail}：應用={ApplicationName}, ClientId={ClientId}, 備註={Comment}",
            toEmail, applicationName, clientId, reviewComment);
        return Task.CompletedTask;
    }

    public Task SendRejectedAsync(
        string toEmail,
        string applicationName,
        string rejectionReason,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("模擬寄送退件通知信至 {ToEmail}：應用={ApplicationName}, 原因={Reason}",
            toEmail, applicationName, rejectionReason);
        return Task.CompletedTask;
    }
}
