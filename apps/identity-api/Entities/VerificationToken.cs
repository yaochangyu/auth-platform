namespace IdentityApi.Entities;

public class VerificationToken
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public Member? Member { get; set; }

    public required string TokenHash { get; set; }

    public VerificationTokenPurpose Purpose { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    // 用途專屬的附帶資料：EmailChange 時為待確認的新 Email。
    public string? Payload { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    // #113：TwoFactorChallenge 由社群登入發出時為 true，第二步建立的 Session 才能歸類為社群。
    public bool ViaSocial { get; set; }

    // #125：TwoFactorChallenge 由 LDAP pwdReset=TRUE 帳號發出時為 true，第二步不連 LDAP 也能觸發強制改密碼。
    public bool PasswordResetRequired { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
