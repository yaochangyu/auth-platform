using IdentityApi.Domain;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.OAuth;

// 只讀、不更新最後活動時間（UserInfo 用；換票與 Cookie 走 SessionStore.CheckAsync）；有效條件與 SessionPolicy 同一份。
public class DatabaseSessionDirectory(IdentityApiDbContext dbContext, TimeProvider timeProvider) : ISessionDirectory
{
    public async Task<bool> IsActiveAsync(Guid sessionId, Guid memberId, CancellationToken ct = default)
    {
        var row = await dbContext.Sessions
            .AsNoTracking()
            .Where(session => session.Id == sessionId && session.MemberId == memberId)
            .Select(session => new { session.CreatedAt, session.LastSeenAt, session.RevokedAt })
            .SingleOrDefaultAsync(ct);
        return row is not null && SessionPolicy.IsActive(row.CreatedAt, row.LastSeenAt, row.RevokedAt, timeProvider.GetUtcNow());
    }
}
