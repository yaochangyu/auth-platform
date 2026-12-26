using MailKit.Security;

namespace AdminApi.Email;

public class ReviewEmailOptions
{
    public const string SectionName = "Smtp";

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 1025;
    public string FromEmail { get; set; } = "no-reply@1111.com.tw";
    public string FromName { get; set; } = "Auth Platform 審查中心";
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.Auto;
    public int TimeoutMs { get; set; } = 120_000;
}
