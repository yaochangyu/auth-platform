namespace IdentityApi.Entities;

// ADR-0012：信任此裝置。只存權杖雜湊，搭配獨立長效 Cookie；存在伺服器端才能在改密碼、關閉 2FA 等時一次清除。
public class TrustedDevice
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}
