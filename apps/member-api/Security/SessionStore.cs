using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Security;

public enum SessionCheck
{
    Invalid,
    Active,
    Touched,
}

public class SessionStore(MemberApiDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<Guid> CreateAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var session = new Session { Id = Guid.NewGuid(), MemberId = memberId, CreatedAt = now, LastSeenAt = now };
        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);
        return session.Id;
    }

    public async Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await dbContext.Sessions
            .Where(session => session.Id == sessionId && session.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.RevokedAt, now), cancellationToken);
    }

    // 每次 Cookie 驗證都查一次（主鍵查詢，不加快取，理由同 ADR-0002）；有活動時以節流間隔更新最後活動時間。
    public async Task<SessionCheck> CheckAsync(Guid sessionId, Guid memberId, CancellationToken cancellationToken)
    {
        var session = await dbContext.Sessions
            .Where(candidate => candidate.Id == sessionId && candidate.MemberId == memberId)
            .Select(candidate => new { candidate.CreatedAt, candidate.LastSeenAt, candidate.RevokedAt })
            .SingleOrDefaultAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();

        if (session is null || !SessionPolicy.IsActive(session.CreatedAt, session.LastSeenAt, session.RevokedAt, now))
        {
            return SessionCheck.Invalid;
        }

        if (!SessionPolicy.ShouldTouch(session.LastSeenAt, now))
        {
            return SessionCheck.Active;
        }

        await dbContext.Sessions
            .Where(candidate => candidate.Id == sessionId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.LastSeenAt, now), cancellationToken);
        return SessionCheck.Touched;
    }
}
