using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum LinkSocialOutcome
{
    Linked,
    AlreadyLinked,
    Failed,
}

// 已登入會員的社群帳號管理：把社群身分綁到「目前會員」、解除綁定。
public class SocialIdentityHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<LinkSocialOutcome> LinkAsync(Guid memberId, SocialProfile profile, CancellationToken cancellationToken)
    {
        var member = await dbContext.Members.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == memberId, cancellationToken);
        if (member is null || member.Status != MemberStatus.Active)
        {
            return LinkSocialOutcome.Failed;
        }

        // 這個社群帳號已被任何會員使用（含自己），或這位會員已綁定同一提供者：不變更資料。
        if (await dbContext.ExternalIdentities.AnyAsync(
            identity => (identity.Provider == profile.Provider && identity.Subject == profile.Subject) || (identity.MemberId == memberId && identity.Provider == profile.Provider),
            cancellationToken))
        {
            return LinkSocialOutcome.AlreadyLinked;
        }

        var now = timeProvider.GetUtcNow();
        try
        {
            // 曾被解除的同一個社群帳號：由已登入的會員重新啟用（不論原本屬於誰），其餘新增一列。
            // 條件式更新只動仍為解除狀態的列，避免並行時覆蓋別人剛完成的綁定。
            var reactivated = await dbContext.ExternalIdentities.IgnoreQueryFilters()
                .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject && identity.UnlinkedAt != null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(identity => identity.MemberId, memberId)
                        .SetProperty(identity => identity.UnlinkedAt, (DateTimeOffset?)null)
                        .SetProperty(identity => identity.LinkedAt, now)
                        .SetProperty(identity => identity.LastLoginAt, (DateTimeOffset?)null),
                    cancellationToken);
            if (reactivated > 0)
            {
                return LinkSocialOutcome.Linked;
            }

            dbContext.ExternalIdentities.Add(new ExternalIdentity
            {
                Id = Guid.NewGuid(),
                MemberId = memberId,
                Provider = profile.Provider,
                Subject = profile.Subject,
                LinkedAt = now,
            });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return LinkSocialOutcome.AlreadyLinked;
        }
        // ExecuteUpdate 的唯一索引衝突不會包成 DbUpdateException。
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return LinkSocialOutcome.AlreadyLinked;
        }

        return LinkSocialOutcome.Linked;
    }

    // 回傳 false 代表這位會員沒有綁定該提供者。
    public async Task<bool> UnlinkAsync(Guid memberId, string provider, CancellationToken cancellationToken)
    {
        var updated = await dbContext.ExternalIdentities
            .Where(identity => identity.MemberId == memberId && identity.Provider == provider)
            .ExecuteUpdateAsync(setters => setters.SetProperty(identity => identity.UnlinkedAt, timeProvider.GetUtcNow()), cancellationToken);
        return updated > 0;
    }
}
