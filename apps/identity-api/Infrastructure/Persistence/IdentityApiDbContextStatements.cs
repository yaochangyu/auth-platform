using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Infrastructure.Persistence;

// 多處共用的 SQL（#216）。只執行語句：例外、日誌、時間、IP 與序列化留在呼叫端。
public static class IdentityApiDbContextStatements
{
    public static Task LockAdministratorRolesAsync(this IdentityApiDbContext dbContext, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();
        return dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
    }

    // 依 search_path 找表，與 InsertAuditLogAsync 一致。
    public static Task<bool> AuditLogsTableExistsAsync(this IdentityApiDbContext dbContext, CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<bool>($"select to_regclass('audit_logs') is not null as \"Value\"")
            .SingleAsync(cancellationToken);

    // requireTransaction 只有「刻意獨立提交」的稽核可傳 false。
    public static Task InsertAuditLogAsync(
        this IdentityApiDbContext dbContext,
        DateTimeOffset occurredAt,
        Guid actorId,
        string clientIp,
        string action,
        string targetType,
        string targetId,
        string detailsJson,
        CancellationToken cancellationToken,
        string? beforeJson = null,
        string? afterJson = null,
        bool requireTransaction = true)
    {
        if (requireTransaction)
        {
            dbContext.EnsureInTransaction();
        }

        return dbContext.Database.ExecuteSqlAsync(
            $"""
             insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
             values ({occurredAt}, {actorId}, {clientIp}, {action}, {targetType}, {targetId}, cast({beforeJson} as jsonb), cast({afterJson} as jsonb), cast({detailsJson} as jsonb))
             """,
            cancellationToken);
    }

    // 沒有交易時，鎖立刻釋放、寫入各自提交，失敗就回不去。
    private static void EnsureInTransaction(this IdentityApiDbContext dbContext)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("取角色鎖與寫入稽核必須在交易內執行。");
        }
    }
}
