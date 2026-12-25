namespace IdentityApi.Entities;

public class Member
{
    public Guid Id { get; set; }

    public required string Email { get; set; }

    // 空值代表「尚未設定密碼」（社群登入建立的會員）：所有驗證密碼的流程遇到空值一律視為驗證失敗。
    public string? PasswordHash { get; set; }

    // #125：密碼來源（database | ldap），建立後不可變更。LDAP 帳號另存 entryUUID。
    public string AuthSource { get; set; } = AuthSources.Database;

    public Guid? LdapEntryUuid { get; set; }

    public bool HasPassword => this.AuthSource == AuthSources.Ldap || !string.IsNullOrEmpty(this.PasswordHash);

    public string AccountType => this.AuthSource == AuthSources.Ldap ? "employee" : "general";

    // #113：密碼有效期限的起算點；沒有密碼者為 null。
    public DateTimeOffset? PasswordChangedAt { get; set; }

    public required string DisplayName { get; set; }

    public MemberStatus Status { get; set; }

    // ADR-0002：密碼變更/重設時刷新，Cookie 驗證中介層比對此值以立即註銷舊裝置的歷史 Session
    public required string SecurityStamp { get; set; }

    // 平台角色（MemberRoles）：一般會員為 member，管理者為 admin、super_admin。沒有自助升級管道。
    // auth-server 在授權範疇含 admin_api 時，於換票當下讀取並寫入 Access Token 的 role claim。
    public string Role { get; set; } = MemberRoles.Member;

    public DateTimeOffset? EmailVerifiedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    // Issue #25: 增量屬性補填
    public DateOnly? Birthday { get; set; }

    public string? Education { get; set; }

    public string? Address { get; set; }

    public string? JobTitle { get; set; }

    // Issue #21 / #35: 手機號碼與簡訊驗證狀態
    public string? PhoneNumber { get; set; }

    public DateTimeOffset? PhoneVerifiedAt { get; set; }
}
