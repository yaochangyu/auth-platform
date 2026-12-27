using System.Data.Common;
using IdentityApi.Directories;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// D11 + D13：將 LDAP pwdChangedTime 鏡像同步與漂移偵測抽成共用；偵測到漂移時於交易內鎖會員列並重查狀態，避免停權失效。
public sealed class LdapMirrorSync(
    IdentityApiDbContext dbContext,
    IConnectedAppRepository connectedApps,
    SessionStore sessionStore,
    SecurityAudit audit)
{
    public async Task<bool> SyncAsync(Member member, DirectoryPasswordState state, CancellationToken cancellationToken)
    {
        if (state.PasswordChangedAt is not { } ldapChangedAt)
        {
            return true;
        }

        if (member.PasswordChangedAt is null)
        {
            member.PasswordChangedAt = ldapChangedAt;
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        if (ldapChangedAt <= member.PasswordChangedAt)
        {
            return true;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {member.Id} for update", cancellationToken);
        await dbContext.Entry(member).ReloadAsync(cancellationToken);
        if (member.Status != MemberStatus.Active)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        if (ldapChangedAt > member.PasswordChangedAt)
        {
            member.PasswordChangedAt = ldapChangedAt;
            member.SecurityStamp = Guid.NewGuid().ToString("N");
            await sessionStore.StageRevokeForMemberAsync(member.Id, null, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);
            try
            {
                await audit.WriteAsync(
                    dbContext,
                    member.Id,
                    AuditActions.LdapDrift,
                    new { reason = LdapDriftReasons.PwdChangedTimeNewer, authSource = member.AuthSource },
                    cancellationToken);
            }
            catch (DbException ex)
            {
                throw new AuditUnavailableException(ex);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        return true;
    }
}
