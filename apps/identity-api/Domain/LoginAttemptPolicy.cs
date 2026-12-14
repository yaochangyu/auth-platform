namespace IdentityApi.Domain;

public static class LoginAttemptPolicy
{
    // 登入紀錄保留與查詢範圍（ADR-0012）。
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    public const int MaxListed = 100;
}
