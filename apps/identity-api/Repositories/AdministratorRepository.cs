using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityApi.Repositories;

public class AdministratorRepository(IdentityApiDbContext dbContext) : IAdministratorRepository
{
    public Task<List<Member>> ListAdministratorsAsync(CancellationToken cancellationToken) =>
        ToListAsync(dbContext.Members.Where(member => member.Role == MemberRoles.Admin || member.Role == MemberRoles.SuperAdmin), cancellationToken);

    // lower(email) 已為唯一索引。
    public Task<List<Member>> ListByEmailAsync(string email, CancellationToken cancellationToken) =>
        ToListAsync(dbContext.Members.Where(member => member.Email.ToLower() == email), cancellationToken);

    public Task<Member?> FindByIdAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Members.SingleOrDefaultAsync(member => member.Id == memberId, cancellationToken);

    public async Task<IRoleChangeTransaction> BeginRoleChangeAsync(CancellationToken cancellationToken)
    {
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }

        return new RoleChangeTransaction(transaction);
    }

    public Task<bool> IsActiveSuperAdminAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.IsActiveSuperAdminAsync(memberId, cancellationToken);

    // audit_logs 由 admin-api 的 migration 建立（同 #107）。
    public Task<bool> IsAuditReadyAsync(CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<bool>($"select to_regclass('audit_logs') is not null as \"Value\"")
            .SingleAsync(cancellationToken);

    public async Task SaveRoleChangeAsync(OutboxMessage notification, CancellationToken cancellationToken)
    {
        this.EnsureInTransaction();
        dbContext.OutboxMessages.Add(notification);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task WriteRoleChangeAuditAsync(RoleChangeAudit entry, CancellationToken cancellationToken)
    {
        this.EnsureInTransaction();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
             values ({entry.OccurredAt}, {entry.ActorId}, {entry.ClientIp}, {entry.Action}, 'member', {entry.TargetId.ToString()}, cast({entry.BeforeJson} as jsonb), cast({entry.AfterJson} as jsonb), cast({entry.DetailsJson} as jsonb))
             """,
            cancellationToken);
    }

    // 沒有交易時寫入會各自提交，稽核失敗就回不去。
    private void EnsureInTransaction()
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("角色異動的寫入必須在 BeginRoleChangeAsync 的交易內執行。");
        }
    }

    private static Task<List<Member>> ToListAsync(IQueryable<Member> query, CancellationToken cancellationToken) =>
        query.AsNoTracking().OrderBy(member => member.CreatedAt).ToListAsync(cancellationToken);

    private sealed class RoleChangeTransaction(IDbContextTransaction transaction) : IRoleChangeTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
