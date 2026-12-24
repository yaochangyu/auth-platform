using IdentityApi.Entities;

namespace IdentityApi.Domain;

// #113：禁止沿用目前及前 3 次密碼；有密碼的會員每 180 天須變更。規格見 docs/specs/password-policy.md。
public static class PasswordPolicy
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(180);

    public static readonly TimeSpan WarningWindow = TimeSpan.FromDays(14);

    public const int HistorySize = 3;

    // 沒有密碼（只用社群登入）者回 null。有密碼但沒有起算時間（例如滾動部署時舊版寫入的會員）以建立時間起算，不可永不到期。
    public static DateTimeOffset? ExpiresAt(string? passwordHash, DateTimeOffset? changedAt, DateTimeOffset createdAt) =>
        string.IsNullOrEmpty(passwordHash) ? null : (changedAt ?? createdAt) + MaxAge;

    public static DateTimeOffset? ExpiresAt(Member member) => ExpiresAt(member.PasswordHash, member.PasswordChangedAt, member.CreatedAt);

    public static bool IsExpired(DateTimeOffset? expiresAt, DateTimeOffset now) => expiresAt is { } value && now >= value;

    public static bool IsExpiringSoon(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        expiresAt is { } value && now < value && now >= value - WarningWindow;
}
