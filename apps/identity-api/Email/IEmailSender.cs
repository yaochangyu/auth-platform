namespace IdentityApi.Email;

public interface IEmailSender
{
    Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken);

    // fromName 為 null 時用系統預設名稱；沒有寄件者概念的實作可忽略它，沿用此預設方法。
    Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken) =>
        this.SendAsync(toEmail, subject, body, cancellationToken);

    Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken, Guid? messageId) =>
        this.SendAsync(toEmail, subject, body, fromName, cancellationToken);
}
