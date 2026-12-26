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
        this.SendAsync(toEmail, subject, body, null, cancellationToken);

    public async Task SendAsync(string toEmail, string subject, string body, string? fromName, CancellationToken cancellationToken)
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
                logger.LogWarning(ex, "透過 SMTP ({Host}:{Port}) 寄信成功後斷線失敗（不影響寄信結果）：{ErrorMessage}",
                    _options.Host, _options.Port, ex.Message);
            }

            logger.LogInformation("成功透過 SMTP ({Host}:{Port}) 發送信件至 {ToEmail}：{Subject}",
                _options.Host, _options.Port, toEmail, subject);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "透過 SMTP ({Host}:{Port}) 發送信件至 {ToEmail} 失敗：{ErrorMessage}",
                _options.Host, _options.Port, toEmail, ex.Message);
            throw;
        }
    }
}
