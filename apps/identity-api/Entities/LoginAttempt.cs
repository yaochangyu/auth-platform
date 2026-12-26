namespace IdentityApi.Entities;

// ADR-0012：每次「找得到會員」的登入嘗試（成功與失敗）。與 Session 為兩個獨立概念，成功時以 SessionId 關聯。
// 含完整 IP（個資）：僅限本人查詢，保留 90 天，不得寫入應用程式日誌。
public class LoginAttempt
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public bool Succeeded { get; set; }

    // 成功時為 null；其餘為 invalid-password、invalid-second-factor、backoff、password-disabled、member-not-active、member-suspended。
    public string? FailureReason { get; set; }

    // 登入方式：password、trusted-device、two-factor（含社群登入後的第二步）或社群提供者名稱。
    public string Method { get; set; } = "password";

    public string IpAddress { get; set; } = string.Empty;

    public string? CountryCode { get; set; }

    public string? City { get; set; }

    public string DeviceType { get; set; } = "unknown";

    public string OperatingSystem { get; set; } = "unknown";

    public string Browser { get; set; } = "unknown";

    public Guid? SessionId { get; set; }
}
