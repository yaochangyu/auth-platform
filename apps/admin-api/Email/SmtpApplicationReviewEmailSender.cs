using MailKit.Net.Smtp;
using Microsoft.Extensions.Options;
using MimeKit;

namespace AdminApi.Email;

public class SmtpApplicationReviewEmailSender(
    IOptions<ReviewEmailOptions> options,
    IConfiguration configuration,
    ILogger<SmtpApplicationReviewEmailSender> logger) : IApplicationReviewEmailSender
{
    private readonly ReviewEmailOptions _options = options.Value;

    public Task SendApprovedAsync(
        string toEmail,
        string applicationName,
        string clientId,
        string? reviewComment,
        CancellationToken cancellationToken)
    {
        var devWebUrl = (configuration["Admin:DeveloperWebPublicBaseUrl"] ?? "http://localhost:8092").TrimEnd('/');
        var note = string.IsNullOrWhiteSpace(reviewComment) ? string.Empty : $"\n審核備註：{reviewComment}\n";
        var body =
            $"您好，\n\n您申請的應用程式「{applicationName}」已通過平台管理員審核並核准上線！\n" +
            $"Client ID：{clientId}\n" +
            note +
            $"\n請前往開發者後台發行 Client Secret 或建立 API Key 開始串接：\n{devWebUrl}/apps\n";

        return this.SendCoreAsync(toEmail, $"【核准通知】應用程式「{applicationName}」已通過審核", body, cancellationToken);
    }

    public Task SendRejectedAsync(
        string toEmail,
        string applicationName,
        string rejectionReason,
        CancellationToken cancellationToken)
    {
        var devWebUrl = (configuration["Admin:DeveloperWebPublicBaseUrl"] ?? "http://localhost:8092").TrimEnd('/');
        var body =
            $"您好，\n\n您申請的應用程式「{applicationName}」未通過此次審核，已被退回修正。\n" +
            $"退件原因：{rejectionReason}\n\n" +
            $"請前往開發者後台修改申請資料與 OAuth 設定後重新送出審核：\n{devWebUrl}/apps\n";

        return this.SendCoreAsync(toEmail, $"【退件通知】應用程式「{applicationName}」需修改後重新送審", body, cancellationToken);
    }

    private async Task SendCoreAsync(string toEmail, string subject, string body, CancellationToken cancellationToken)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(this._options.FromName, this._options.FromEmail));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;
        message.Body = new BodyBuilder { TextBody = body }.ToMessageBody();

        using var client = new SmtpClient { Timeout = this._options.TimeoutMs };
        await client.ConnectAsync(this._options.Host, this._options.Port, this._options.Security, cancellationToken);
        if (!string.IsNullOrWhiteSpace(this._options.UserName) && !string.IsNullOrWhiteSpace(this._options.Password))
        {
            await client.AuthenticateAsync(this._options.UserName, this._options.Password, cancellationToken);
        }

        await client.SendAsync(message, cancellationToken);
        // 信件已被 SMTP 收下，斷線失敗不影響寄送結果。
        try
        {
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "透過 SMTP ({Host}:{Port}) 寄信成功後斷線失敗（不影響寄信結果）。",
                this._options.Host, this._options.Port);
        }

        logger.LogInformation("已透過 SMTP ({Host}:{Port}) 寄送審核通知信至 {ToEmail}：{Subject}",
            this._options.Host, this._options.Port, toEmail, subject);
    }
}
