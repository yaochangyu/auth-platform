namespace AdminApi.Email;

public interface IApplicationReviewEmailSender
{
    Task SendApprovedAsync(
        string toEmail,
        string applicationName,
        string clientId,
        string? reviewComment,
        CancellationToken cancellationToken);

    Task SendRejectedAsync(
        string toEmail,
        string applicationName,
        string rejectionReason,
        CancellationToken cancellationToken);
}
