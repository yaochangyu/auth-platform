using System.Data.Common;
using System.Text.Json;
using AuthShared;
using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIddict.Abstractions;

namespace IdentityApi.Handlers;

public enum MemberSuspensionOutcome
{
    Success,
    CannotSuspendSelf,
    InvalidCurrentPassword,
    ActorNotAuthorized,
    MemberNotFound,
    CannotSuspendAdministrator,
    CannotReinstateAdministrator,
    MemberAlreadySuspended,
    MemberNotActive,
    MemberNotSuspended,
    AuditNotReady,
}

public record MemberSuspensionResult(
    MemberSuspensionOutcome Outcome,
    MemberSuspensionResponse? Suspension = null,
    MemberReinstatementResponse? Reinstatement = null);

// 會員停權、復權與連帶緊急斷路（#124；本單只處理資料庫帳號部分）。
public class MemberSuspensionHandler(
    IdentityApiDbContext dbContext,
    AuthServerDbContext authDbContext,
    IOpenIddictApplicationManager clients,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IDirectoryAccounts directoryAccounts,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    PasswordReentryGuard passwordGuard,
    ILogger<MemberSuspensionHandler> logger)
{
    public const string SuspendedSubject = "您的帳號已被停權";
    public const string ReinstatedSubject = "您的帳號已恢復使用";

    public async Task<AdministratorListResponse> SearchAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = email.ToLowerInvariant();
        var members = await dbContext.Members
            .AsNoTracking()
            .Where(member => member.Email.ToLower() == normalized)
            .OrderBy(member => member.CreatedAt)
            .ToListAsync(cancellationToken);
        return new AdministratorListResponse([.. members.Select(AdministratorResponse.From)]);
    }

    public async Task<MemberSuspensionResult> SuspendAsync(
        Guid actorId, MemberSuspensionRequest request, string clientIp, CancellationToken cancellationToken)
    {
        try
        {
            return await this.SuspendCoreAsync(actorId, request, clientIp, cancellationToken);
        }
        catch (AuditUnavailableException ex)
        {
            logger.LogError(ex, "會員停權稽核紀錄寫入失敗（MemberId={MemberId}）", request.MemberId);
            return new(MemberSuspensionOutcome.AuditNotReady);
        }
    }

    private async Task<MemberSuspensionResult> SuspendCoreAsync(
        Guid actorId, MemberSuspensionRequest request, string clientIp, CancellationToken cancellationToken)
    {
        if (request.MemberId == actorId)
        {
            return new(MemberSuspensionOutcome.CannotSuspendSelf);
        }

        // 密碼驗證在查對象與開啟交易之前（它自帶交易）。
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword!, cancellationToken))
        {
            return new(MemberSuspensionOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveAdminOrSuperAdminAsync(actorId, cancellationToken))
        {
            return new(MemberSuspensionOutcome.ActorNotAuthorized);
        }

        // 鎖定順序必須為「會員列 → 應用列」，與 admin-api 核准／取消停用一致，避免互鎖與漏斷路。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {request.MemberId} for update", cancellationToken);
        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(MemberSuspensionOutcome.MemberNotFound);
        }

        if (MemberRoles.IsAdministrator(target.Role))
        {
            return new(MemberSuspensionOutcome.CannotSuspendAdministrator);
        }

        if (target.Status == MemberStatus.Suspended)
        {
            return new(MemberSuspensionOutcome.MemberAlreadySuspended);
        }

        if (target.Status != MemberStatus.Active)
        {
            return new(MemberSuspensionOutcome.MemberNotActive);
        }

        if (!await this.IsAuditReadyAsync(cancellationToken))
        {
            return new(MemberSuspensionOutcome.AuditNotReady);
        }

        var now = timeProvider.GetUtcNow();
        var trimmedReason = request.Reason!.Trim();

        target.Status = MemberStatus.Suspended;
        target.UpdatedAt = now;
        target.SecurityStamp = Guid.NewGuid().ToString("N");

        await sessionStore.StageRevokeForMemberAsync(target.Id, exceptSessionId: null, cancellationToken);
        await dbContext.TrustedDevices.Where(device => device.MemberId == target.Id).ExecuteDeleteAsync(cancellationToken);
        await dbContext.VerificationTokens
            .Where(token => token.MemberId == target.Id && token.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);

        var suspendedApps = new List<SuspendedApplicationSummary>();
        var totalKeys = 0;
        long totalAuths = 0;
        long totalTokens = 0;

        await this.InCurrentTransactionAsync(async () =>
        {
            await tokens.RevokeBySubjectAsync(target.Id.ToString(), cancellationToken);
            await authorizations.RevokeBySubjectAsync(target.Id.ToString(), cancellationToken);

            if (await this.IsDeveloperTablesReadyAsync(cancellationToken))
            {
                var activeApps = await dbContext.Database
                    .SqlQuery<DeveloperAppRow>(
                        $"""
                         select id, name, client_id
                         from developer_applications
                         where owner_member_id = {target.Id} and status = {(int)ApplicationStatus.Active}
                         order by id
                         for update
                         """)
                    .ToListAsync(cancellationToken);

                // 鎖定順序已透過上方 order by id for update 一次取得；逐筆處理是為了各應用的跨 DbContext 斷路統計與個別 application.suspend 稽核紀錄。
                foreach (var app in activeApps)
                {
                    var counts = await ApplicationCircuitBreaker.TripAsync(
                        dbContext, clients, authorizations, tokens, app.Id, app.ClientId, now, cancellationToken);

                    await dbContext.Database.ExecuteSqlAsync(
                        $"""
                         update developer_applications
                         set status = {(int)ApplicationStatus.Suspended}, updated_at = {now}
                         where id = {app.Id}
                         """,
                        cancellationToken);

                    var appBefore = JsonSerializer.Serialize(new { status = ApplicationStatus.Active.ToString() });
                    var appAfter = JsonSerializer.Serialize(new { status = ApplicationStatus.Suspended.ToString() });
                    var appDetails = ApplicationCircuitBreaker.BuildSuspendAuditDetailsJson(
                        trimmedReason, app.ClientId, counts, target.Id);
                    await this.InsertAuditLogAsync(
                        now, actorId, clientIp, "application.suspend", "application", app.Id.ToString(), appBefore, appAfter, appDetails, cancellationToken);

                    suspendedApps.Add(new SuspendedApplicationSummary(app.Id, app.Name, app.ClientId));
                    totalKeys += counts.RevokedApiKeys;
                    totalAuths += counts.RevokedAuthorizations;
                    totalTokens += counts.RevokedTokens;
                }
            }
        }, cancellationToken);

        dbContext.OutboxMessages.Add(BuildSuspensionEmail(target.Email, suspendedApps, now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var memberBefore = JsonSerializer.Serialize(new { status = MemberStatus.Active.ToString() });
        var memberAfter = JsonSerializer.Serialize(new { status = MemberStatus.Suspended.ToString() });
        var memberDetails = JsonSerializer.Serialize(new
        {
            email = target.Email,
            authSource = target.AuthSource,
            reason = trimmedReason,
            suspendedApplications = suspendedApps.Count,
        });
        await this.InsertAuditLogAsync(
            now, actorId, clientIp, "member.disable", "member", target.Id.ToString(), memberBefore, memberAfter, memberDetails, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var directorySynced = target.AuthSource != AuthSources.Ldap || await this.SyncSuspensionToLdapAsync(target.Id);

        return new(
            MemberSuspensionOutcome.Success,
            Suspension: new MemberSuspensionResponse(
                AdministratorResponse.From(target),
                suspendedApps,
                new MemberCircuitBreakerSummary(totalKeys, totalAuths, totalTokens),
                directorySynced));
    }

    public async Task<MemberSuspensionResult> ReinstateAsync(
        Guid actorId, MemberReinstatementRequest request, string clientIp, CancellationToken cancellationToken)
    {
        try
        {
            return await this.ReinstateCoreAsync(actorId, request, clientIp, cancellationToken);
        }
        catch (AuditUnavailableException ex)
        {
            logger.LogError(ex, "會員復權稽核紀錄寫入失敗（MemberId={MemberId}）", request.MemberId);
            return new(MemberSuspensionOutcome.AuditNotReady);
        }
    }

    private async Task<MemberSuspensionResult> ReinstateCoreAsync(
        Guid actorId, MemberReinstatementRequest request, string clientIp, CancellationToken cancellationToken)
    {
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword!, cancellationToken))
        {
            return new(MemberSuspensionOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveAdminOrSuperAdminAsync(actorId, cancellationToken))
        {
            return new(MemberSuspensionOutcome.ActorNotAuthorized);
        }

        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {request.MemberId} for update", cancellationToken);
        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(MemberSuspensionOutcome.MemberNotFound);
        }

        if (MemberRoles.IsAdministrator(target.Role))
        {
            return new(MemberSuspensionOutcome.CannotReinstateAdministrator);
        }

        if (target.Status != MemberStatus.Suspended)
        {
            return new(MemberSuspensionOutcome.MemberNotSuspended);
        }

        if (!await this.IsAuditReadyAsync(cancellationToken))
        {
            return new(MemberSuspensionOutcome.AuditNotReady);
        }

        var now = timeProvider.GetUtcNow();
        var trimmedReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();

        target.Status = MemberStatus.Active;
        target.UpdatedAt = now;

        var stillSuspendedApps = new List<SuspendedApplicationSummary>();
        if (await this.IsDeveloperTablesReadyAsync(cancellationToken))
        {
            var rows = await dbContext.Database
                .SqlQuery<DeveloperAppRow>(
                    $"""
                     select id, name, client_id
                     from developer_applications
                     where owner_member_id = {target.Id} and status = {(int)ApplicationStatus.Suspended}
                     order by created_at desc, id
                     """)
                .ToListAsync(cancellationToken);
            stillSuspendedApps.AddRange(rows.Select(row => new SuspendedApplicationSummary(row.Id, row.Name, row.ClientId)));
        }

        dbContext.OutboxMessages.Add(BuildReinstatementEmail(target.Email, now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var before = JsonSerializer.Serialize(new { status = MemberStatus.Suspended.ToString() });
        var after = JsonSerializer.Serialize(new { status = MemberStatus.Active.ToString() });
        var details = JsonSerializer.Serialize(new
        {
            email = target.Email,
            authSource = target.AuthSource,
            reason = trimmedReason,
        });
        await this.InsertAuditLogAsync(
            now, actorId, clientIp, "member.enable", "member", target.Id.ToString(), before, after, details, cancellationToken);

        // ADR-0017：稽核寫入成功後才清除 OpenLDAP pwdEndTime，最後提交；LDAP 失敗回 503（由全域例外處理對應）。
        if (target.AuthSource == AuthSources.Ldap)
        {
            await directoryAccounts.SetEndTimeAsync(target.Id, suspended: false, CancellationToken.None);
        }

        // LDAP 已寫入，不因用戶端斷線而取消提交。
        await transaction.CommitAsync(CancellationToken.None);

        return new(
            MemberSuspensionOutcome.Success,
            Reinstatement: new MemberReinstatementResponse(AdministratorResponse.From(target), stillSuspendedApps));
    }

    private async Task<bool> SyncSuspensionToLdapAsync(Guid memberId)
    {
        try
        {
            // I3：提交後重新鎖列，確認仍為 Suspended 才寫入 pwdEndTime。
            await using var tx = await dbContext.Database.BeginTransactionAsync(CancellationToken.None);
            await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for update", CancellationToken.None);
            var status = await dbContext.Members
                .AsNoTracking()
                .Where(m => m.Id == memberId)
                .Select(m => (MemberStatus?)m.Status)
                .SingleOrDefaultAsync(CancellationToken.None);
            if (status != MemberStatus.Suspended)
            {
                return true;
            }

            await directoryAccounts.SetEndTimeAsync(memberId, suspended: true, CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "停權已提交，但同步 OpenLDAP pwdEndTime 失敗（MemberId={MemberId}），將由定期比對補寫。", memberId);
            return false;
        }
    }

    private Task<bool> IsAuditReadyAsync(CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<bool>($"select to_regclass('audit_logs') is not null as \"Value\"")
            .SingleAsync(cancellationToken);

    private Task<bool> IsDeveloperTablesReadyAsync(CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<bool>($"select to_regclass('developer_applications') is not null as \"Value\"")
            .SingleAsync(cancellationToken);

    private async Task InsertAuditLogAsync(
        DateTimeOffset now,
        Guid actorId,
        string clientIp,
        string action,
        string targetType,
        string targetId,
        string beforeJson,
        string afterJson,
        string detailsJson,
        CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                 insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
                 values ({now}, {actorId}, {clientIp}, {action}, {targetType}, {targetId}, cast({beforeJson} as jsonb), cast({afterJson} as jsonb), cast({detailsJson} as jsonb))
                 """,
                cancellationToken);
        }
        catch (DbException ex)
        {
            throw new AuditUnavailableException(ex);
        }
    }

    private async Task InCurrentTransactionAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("停權必須在 IdentityApiDbContext 的交易內執行");
        var connectionString = authDbContext.Database.GetConnectionString();
        authDbContext.Database.SetDbConnection(dbContext.Database.GetDbConnection());
        try
        {
            await authDbContext.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
            await action();
        }
        finally
        {
            await authDbContext.Database.UseTransactionAsync(null, CancellationToken.None);
            authDbContext.Database.SetDbConnection(null);
            authDbContext.Database.SetConnectionString(connectionString);
        }
    }

    private static OutboxMessage BuildSuspensionEmail(string toEmail, IReadOnlyList<SuspendedApplicationSummary> suspendedApps, DateTimeOffset now)
    {
        var appsNotice = suspendedApps.Count == 0
            ? string.Empty
            : $"\n\n以下啟用中的開發者應用專案已一併暫停：{string.Join("、", suspendedApps.Select(app => app.Name))}";
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = toEmail,
            Subject = SuspendedSubject,
            Body = $"您的會員帳號已於 {now:yyyy-MM-dd HH:mm:ss} (UTC) 停權。如有疑問請聯繫平台客服。{appsNotice}",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        };
    }

    private static OutboxMessage BuildReinstatementEmail(string toEmail, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        ToEmail = toEmail,
        Subject = ReinstatedSubject,
        Body = $"您的會員帳號已於 {now:yyyy-MM-dd HH:mm:ss} (UTC) 恢復使用。",
        CreatedAt = now,
        MaxRetries = OutboxMessage.NotificationMaxRetries,
    };

    private sealed record DeveloperAppRow(Guid Id, string Name, string ClientId);
}
