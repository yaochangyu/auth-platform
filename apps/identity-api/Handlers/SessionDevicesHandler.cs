using IdentityApi.Domain;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public record SessionDto(
    Guid SessionId,
    bool IsCurrent,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    string? CountryCode,
    string? City,
    string DeviceType,
    string OperatingSystem,
    string Browser);

public record SessionListResponse(IReadOnlyList<SessionDto> Items);

public enum RevokeSessionOutcome
{
    Revoked,
    IsCurrentSession,
    NotFound,
}

// 登入中的裝置 = 有效的 Session（規則見 SessionPolicy）；地點與裝置取自該 Session 最早一筆成功登入紀錄。
public class SessionDevicesHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<SessionListResponse> ListAsync(Guid memberId, Guid currentSessionId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var idleSince = now - SessionPolicy.IdleTimeout;
        var createdSince = now - SessionPolicy.AbsoluteLifetime;

        var sessions = await dbContext.Sessions
            .AsNoTracking()
            .Where(session => session.MemberId == memberId && session.RevokedAt == null
                && session.LastSeenAt > idleSince && session.CreatedAt > createdSince)
            .OrderByDescending(session => session.LastSeenAt)
            .ThenByDescending(session => session.CreatedAt)
            .ToListAsync(cancellationToken);

        var sessionIds = sessions.Select(session => session.Id).ToList();
        var attempts = (await dbContext.LoginAttempts
                .AsNoTracking()
                .Where(attempt => attempt.Succeeded && attempt.SessionId != null && sessionIds.Contains(attempt.SessionId.Value))
                .OrderBy(attempt => attempt.OccurredAt)
                .ToListAsync(cancellationToken))
            .GroupBy(attempt => attempt.SessionId!.Value)
            .ToDictionary(group => group.Key, group => group.First());

        var items = sessions.Select(session =>
        {
            attempts.TryGetValue(session.Id, out var attempt);
            return new SessionDto(
                session.Id, session.Id == currentSessionId, session.CreatedAt, session.LastSeenAt,
                attempt?.CountryCode, attempt?.City,
                attempt?.DeviceType ?? "unknown", attempt?.OperatingSystem ?? "unknown", attempt?.Browser ?? "unknown");
        }).ToList();
        return new SessionListResponse(items);
    }

    public async Task<RevokeSessionOutcome> RevokeAsync(Guid memberId, Guid currentSessionId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (sessionId == currentSessionId)
        {
            return RevokeSessionOutcome.IsCurrentSession;
        }

        var now = timeProvider.GetUtcNow();
        var idleSince = now - SessionPolicy.IdleTimeout;
        var createdSince = now - SessionPolicy.AbsoluteLifetime;
        var revoked = await dbContext.Sessions
            .Where(session => session.Id == sessionId && session.MemberId == memberId && session.RevokedAt == null
                && session.LastSeenAt > idleSince && session.CreatedAt > createdSince)
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.RevokedAt, now), cancellationToken);
        return revoked == 1 ? RevokeSessionOutcome.Revoked : RevokeSessionOutcome.NotFound;
    }
}
