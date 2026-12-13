using Microsoft.EntityFrameworkCore;

namespace AuthServer.Infrastructure;

// ponytail: 與 member-api 共用資料庫，直接讀 sessions（耦合其 schema，同 DatabaseMemberDirectory）。
// 有效條件須與 member-api 的 SessionPolicy 一致：未撤銷、閒置未滿 14 天、建立未滿 30 天。
public class DatabaseSessionDirectory(AuthServerDbContext dbContext, TimeProvider timeProvider) : ISessionDirectory
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromDays(14);
    private static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(30);

    private sealed record SessionRow(DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, DateTimeOffset? RevokedAt);

    public async Task<bool> IsActiveAsync(Guid sessionId, Guid memberId, CancellationToken ct = default)
    {
        var row = await dbContext.Database
            .SqlQuery<SessionRow>($"select created_at, last_seen_at, revoked_at from sessions where id = {sessionId} and member_id = {memberId}")
            .Cast<SessionRow?>()
            .SingleOrDefaultAsync(ct);
        var now = timeProvider.GetUtcNow();
        return row is not null && row.RevokedAt is null && now - row.LastSeenAt < IdleTimeout && now - row.CreatedAt < AbsoluteLifetime;
    }
}
