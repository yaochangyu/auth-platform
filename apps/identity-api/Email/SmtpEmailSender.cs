using MailKit.Net.Smtp;
using Microsoft.Extensions.Options;
using MimeKit;

namespace IdentityApi.Email;

public class SmtpEmailSender(
    IOptions<SmtpOptions> options,
    ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private readonly SmtpOptions _options = options.Value;

    public Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken) =>
        this.SendAsync(toEmail, subject, body, null, cancellationToken, null);

    public Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken) =>
        this.SendAsync(toEmail, subject, body, fromName, cancellationToken, null);

    public async Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken, Guid? messageId)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName ?? _options.FromName, _options.FromEmail));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;

        var bodyBuilder = new BodyBuilder();
        // 只看開頭：純文字信中夾帶的使用者輸入（例如退件原因）不能把整封信變成 HTML
        var start = body.TrimStart();
        if (start.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase))
        {
            bodyBuilder.HtmlBody = body;
        }
        else
        {
            bodyBuilder.TextBody = body;
        }

        message.Body = bodyBuilder.ToMessageBody();

        using var client = new SmtpClient();
        client.Timeout = _options.TimeoutMs;
        try
        {
            await client.ConnectAsync(_options.Host, _options.Port, _options.Security, cancellationToken);

            if (!string.IsNullOrWhiteSpace(_options.UserName) && !string.IsNullOrWhiteSpace(_options.Password))
            {
                await client.AuthenticateAsync(_options.UserName, _options.Password, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);

            try
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 寄信已成功送出，停機取消僅略過禮貌性斷線，不視為寄信失敗亦不記誤報警告
            }
            catch (Exception ex)
            {
                logger.LogWarning("透過 SMTP ({Host}:{Port}) 寄信成功後斷線失敗（不影響寄信結果，MessageId: {MessageId}，ExceptionType: {ExceptionType}）",
                    _options.Host, _options.Port, messageId, ex.GetType().Name);
            }

            logger.LogInformation("成功透過 SMTP ({Host}:{Port}) 發送信件（MessageId: {MessageId}）",
                _options.Host, _options.Port, messageId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 不記錄例外物件與收件人，避免 SmtpException 夾帶收件人 Email
            logger.LogError("透過 SMTP ({Host}:{Port}) 發送信件失敗（MessageId: {MessageId}，ExceptionType: {ExceptionType}）",
                _options.Host, _options.Port, messageId, ex.GetType().Name);
            throw;
        }
    }
}
