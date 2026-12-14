using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public class ListLoginAttemptsHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<LoginAttemptListResponse> HandleAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var since = timeProvider.GetUtcNow() - LoginAttemptPolicy.Retention;
        var items = await dbContext.LoginAttempts
            .AsNoTracking()
            .Where(attempt => attempt.MemberId == memberId && attempt.OccurredAt >= since)
            .OrderByDescending(attempt => attempt.OccurredAt)
            .Take(LoginAttemptPolicy.MaxListed)
            .Select(attempt => new LoginAttemptDto(
                attempt.OccurredAt, attempt.Succeeded, attempt.FailureReason, attempt.Method, attempt.IpAddress,
                attempt.CountryCode, attempt.City, attempt.DeviceType, attempt.OperatingSystem, attempt.Browser))
            .ToListAsync(cancellationToken);
        return new LoginAttemptListResponse(items);
    }
}
