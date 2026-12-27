using System.Data.Common;
using System.Text.Json;
using IdentityApi.Directories;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IdentityApi.Workers;

// §9：每 5 分鐘比對資料庫與 OpenLDAP 員工條目，發現平台外變更時依規格處置；多實例以 advisory lock 單一執行。
public sealed class LdapReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<LdapOptions> optionsMonitor,
    TimeProvider timeProvider,
    ILogger<LdapReconciliationWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(Interval, timeProvider, stoppingToken);
            if (!optionsMonitor.CurrentValue.ReconciliationEnabled || !optionsMonitor.CurrentValue.IsConfigured)
            {
                continue;
            }

            try
            {
                await this.RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "OpenLDAP 定期比對執行失敗，下個週期重試");
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var directoryAccounts = scope.ServiceProvider.GetRequiredService<IDirectoryAccounts>();
        var connectedApps = scope.ServiceProvider.GetRequiredService<IConnectedAppRepository>();
        var sessionStore = scope.ServiceProvider.GetRequiredService<SessionStore>();

        await using var lockConn = new NpgsqlConnection(dbContext.Database.GetConnectionString());
        await lockConn.OpenAsync(cancellationToken);
        await using (var lockCmd = lockConn.CreateCommand())
        {
            lockCmd.CommandText = "SELECT pg_try_advisory_lock(hashtext('ldap-reconciliation'))";
            var acquired = (bool)(await lockCmd.ExecuteScalarAsync(cancellationToken) ?? false);
            if (!acquired)
            {
                logger.LogInformation("定期比對略過：已有其他實例執行中");
                return;
            }
        }

        try
        {
            IReadOnlyList<DirectoryEntrySnapshot> entries;
            try
            {
                entries = await directoryAccounts.ListAllEntriesAsync(cancellationToken);
            }
            catch (DirectoryUnavailableException ex)
            {
                logger.LogWarning(ex, "定期比對中止：OpenLDAP 無法使用");
                return;
            }

            var entryById = entries.ToDictionary(e => e.MemberId);
            var ldapMembers = await dbContext.Members
                .AsNoTracking()
                .Where(m => m.AuthSource == AuthSources.Ldap)
                .OrderBy(m => m.Id)
                .ToListAsync(cancellationToken);
            var dbIds = ldapMembers.Select(m => m.Id).ToHashSet();

            foreach (var entry in entries.Where(e => !dbIds.Contains(e.MemberId)))
            {
                logger.LogWarning("OpenLDAP 存在孤兒條目 uid={Uid}（資料庫無對應會員），依規格僅記錄不異動", entry.MemberId);
            }

            foreach (var candidate in ldapMembers)
            {
                entryById.TryGetValue(candidate.Id, out var entry);
                if (!HasCandidateDrift(candidate, entry))
                {
                    continue;
                }

                try
                {
                    await this.ReconcileMemberAsync(candidate.Id, cancellationToken);
                }
                catch (DirectoryUnavailableException ex)
                {
                    // I1/P2：重讀失敗或屬性缺漏整輪放棄，不逐一持鎖等待逾時。
                    logger.LogWarning(ex, "定期比對中止：OpenLDAP 無法使用");
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // P2：單一員工處置失敗不影響後續員工。
                    logger.LogWarning(ex, "定期比對處置員工失敗（MemberId={MemberId}），將於下輪重試", candidate.Id);
                }
            }
        }
        finally
        {
            await using var unlockCmd = lockConn.CreateCommand();
            unlockCmd.CommandText = "SELECT pg_advisory_unlock(hashtext('ldap-reconciliation'))";
            await unlockCmd.ExecuteScalarAsync(CancellationToken.None);
        }

        logger.LogInformation("定期比對完成");
    }

    private static bool HasCandidateDrift(Member member, DirectoryEntrySnapshot? entry)
    {
        if (entry is null || entry.EntryUuid != member.LdapEntryUuid)
        {
            return true;
        }

        if (entry.PasswordChangedAt is { } changedAt
            && (member.PasswordChangedAt is null || changedAt > member.PasswordChangedAt))
        {
            return true;
        }

        if (member.Status == MemberStatus.Suspended && entry.EndTime is null)
        {
            return true;
        }

        if (member.Status == MemberStatus.Active && entry.EndTime is not null)
        {
            return true;
        }

        return !string.Equals(entry.Mail, member.Email, StringComparison.OrdinalIgnoreCase);
    }

    private async Task ReconcileMemberAsync(Guid memberId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var directoryAccounts = scope.ServiceProvider.GetRequiredService<IDirectoryAccounts>();
        var connectedApps = scope.ServiceProvider.GetRequiredService<IConnectedAppRepository>();
        var sessionStore = scope.ServiceProvider.GetRequiredService<SessionStore>();

        // I2：處置前鎖會員列並重讀資料庫與 OpenLDAP，避免與停權／復權／改 Email 併發交錯。
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for update", cancellationToken);
        var member = await dbContext.Members.SingleOrDefaultAsync(m => m.Id == memberId, cancellationToken);
        if (member is null || member.AuthSource != AuthSources.Ldap)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        DirectoryEntrySnapshot? fresh;
        try
        {
            fresh = await directoryAccounts.TryReadEntryAsync(member.Id, cancellationToken);
        }
        catch (DirectoryUnavailableException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        var now = timeProvider.GetUtcNow();
        string? driftReason = null;
        var needEndTimeSync = false;
        var needMailSync = false;

        if (fresh is null)
        {
            driftReason = "entry_missing";
        }
        else if (fresh.EntryUuid != member.LdapEntryUuid)
        {
            driftReason = "entry_uuid_mismatch";
        }
        else
        {
            // I5：停權中員工的密碼變更同樣更新鏡像與撤銷／稽核。
            if (fresh.PasswordChangedAt is { } changedAt
                && (member.PasswordChangedAt is null || changedAt > member.PasswordChangedAt))
            {
                member.PasswordChangedAt = changedAt;
                member.UpdatedAt = now;
                driftReason = LdapDriftReasons.PwdChangedTimeNewer;
            }

            if (member.Status == MemberStatus.Active && fresh.EndTime is not null)
            {
                driftReason ??= "unexpected_pwd_end_time";
            }

            needEndTimeSync = member.Status == MemberStatus.Suspended && fresh.EndTime is null;
            needMailSync = !string.Equals(fresh.Mail, member.Email, StringComparison.OrdinalIgnoreCase);
        }

        if (driftReason is not null)
        {
            var hasActiveSession = await dbContext.Sessions
                .AnyAsync(s => s.MemberId == member.Id && s.RevokedAt == null, cancellationToken);
            await sessionStore.StageRevokeForMemberAsync(member.Id, exceptSessionId: null, cancellationToken);
            await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);

            var wroteAudit = await WriteDriftAuditAsync(dbContext, member.Id, driftReason, now, cancellationToken);
            if (wroteAudit || hasActiveSession)
            {
                member.SecurityStamp = Guid.NewGuid().ToString("N");
                member.UpdatedAt = now;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        // P2：寫入 LDAP 失敗不可連帶回復同一人的撤銷與稽核；仍在鎖內執行（I2）。
        if (needEndTimeSync)
        {
            try
            {
                await directoryAccounts.SetEndTimeAsync(member.Id, suspended: true, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "定期比對補寫 OpenLDAP pwdEndTime 失敗（MemberId={MemberId}），下輪重試", member.Id);
            }
        }

        if (needMailSync)
        {
            try
            {
                await directoryAccounts.UpdateMailAsync(member.Id, member.Email, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "定期比對覆寫 OpenLDAP mail 失敗（MemberId={MemberId}），下輪重試", member.Id);
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<bool> WriteDriftAuditAsync(
        IdentityApiDbContext dbContext,
        Guid memberId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var targetId = memberId.ToString("D");
        // 每次新的 pwdChangedTime 代表一次新的平台外密碼變更，皆須留存稽核；同一變更因鏡像已同步而不重複觸發（見 openldap-integration.md §9）。
        if (reason != LdapDriftReasons.PwdChangedTimeNewer)
        {
            var cutoff = now.AddHours(-24);
            var exists = await dbContext.Database
                .SqlQuery<bool>(
                    $"""
                     select exists(
                         select 1 from audit_logs
                         where action = {AuditActions.LdapDrift}
                           and target_id = {targetId}
                           and details_json->>'reason' = {reason}
                           and occurred_at >= {cutoff}
                     ) as "Value"
                     """)
                .SingleAsync(cancellationToken);
            if (exists)
            {
                return false;
            }
        }

        var json = JsonSerializer.Serialize(new { reason, authSource = AuthSources.Ldap });
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, details_json)
             values ({now}, {Guid.Empty}, 'system', {AuditActions.LdapDrift}, 'member', {targetId}, cast({json} as jsonb))
             """,
            cancellationToken);
        return true;
    }
}
