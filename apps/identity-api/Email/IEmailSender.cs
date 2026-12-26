namespace IdentityApi.Email;

public interface IEmailSender
{
    Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken);

    // #171 步驟 1b 的最小佔位（忽略寄件者名稱）；步驟 3 由 SmtpEmailSender 實作、worker 傳入 outbox 的 from_name。
    Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken) =>
        this.SendAsync(toEmail, subject, body, cancellationToken);
}
