namespace IdentityApi.Domain;

public static class SessionPolicy
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromDays(14);
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    public static bool IsActive(DateTimeOffset createdAt, DateTimeOffset lastSeenAt, DateTimeOffset? revokedAt, DateTimeOffset now) =>
        revokedAt is null && now - lastSeenAt < IdleTimeout && now - createdAt < AbsoluteLifetime;

    public static bool ShouldTouch(DateTimeOffset lastSeenAt, DateTimeOffset now) => now - lastSeenAt >= TouchInterval;
}
