using System.Data.Common;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum AdministratorOutcome
{
    Success,
    CannotRevokeSelf,
    CannotDemoteSelf,
    InvalidCurrentPassword,
    ActorNotAdministrator,
    MemberNotFound,
    AlreadyAdministrator,
    MemberNotActive,
    NotAdministrator,
    SuperAdministratorMustBeDemoted,
    AlreadySuperAdministrator,
    NotSuperAdministrator,
    EmployeeAccountNotAllowed,
    AuditNotReady,
}

// 角色路徑 member ⇄ admin ⇄ super_admin，不可跳級（#123）。
public enum AdministratorChange
{
    Grant,
    Revoke,
    Promote,
    Demote,
}

public record AdministratorResult(AdministratorOutcome Outcome, AdministratorResponse? Member = null);

// 管理員的清單、指派與撤銷（#111）、超級管理員的升降（#123）。退避與停用由 LoginGuard 丟例外，全域 Filter 轉成 429／403。
public class AdministratorHandler(
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    PasswordReentryGuard passwordGuard,
    ILogger<AdministratorHandler> logger)
{
    public const string GrantedSubject = "您已被指派為平台管理員";
    public const string RevokedSubject = "您的平台管理員權限已撤銷";
    public const string PromotedSubject = "您已被指派為超級管理員";
    public const string DemotedSubject = "您的超級管理員權限已撤銷";

    public async Task<AdministratorListResponse> ListAsync(CancellationToken cancellationToken) =>
        await ToListAsync(dbContext.Members.Where(member => member.Role == MemberRoles.Admin || member.Role == MemberRoles.SuperAdmin), cancellationToken);

    // Email 不分大小寫查詢（lower(email) 已為唯一索引）。
    public async Task<AdministratorListResponse> SearchAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = email.ToLowerInvariant();
        return await ToListAsync(dbContext.Members.Where(member => member.Email.ToLower() == normalized), cancellationToken);
    }

    private static async Task<AdministratorListResponse> ToListAsync(IQueryable<Member> query, CancellationToken cancellationToken)
    {
        var members = await query.AsNoTracking().OrderBy(member => member.CreatedAt).ToListAsync(cancellationToken);
        return new AdministratorListResponse([.. members.Select(AdministratorResponse.From)]);
    }

    public async Task<AdministratorResult> ChangeAsync(
        Guid actorId, AdministratorChangeRequest request, AdministratorChange change, string clientIp, CancellationToken cancellationToken)
    {
        if (request.MemberId == actorId && change is AdministratorChange.Revoke or AdministratorChange.Demote)
        {
            return new(change == AdministratorChange.Revoke ? AdministratorOutcome.CannotRevokeSelf : AdministratorOutcome.CannotDemoteSelf);
        }

        // 密碼驗證在查對象之前；它自帶交易，不可包在下面的交易內。
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (actor is null || !await passwordGuard.VerifyAsync(actor, request.CurrentPassword!, cancellationToken))
        {
            return new(AdministratorOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 所有角色異動排隊，取得鎖後重新確認操作者仍有權限：撤銷、降級自己又被禁止，因此至少會留下操作者一位啟用中的超級管理員。
        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveSuperAdminAsync(actorId, cancellationToken))
        {
            return new(AdministratorOutcome.ActorNotAdministrator);
        }

        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(AdministratorOutcome.MemberNotFound);
        }

        if (Reject(change, target) is { } rejected)
        {
            return new(rejected);
        }

        // audit_logs 由 admin-api 的 migration 建立（同 #107）。
        if (!await dbContext.Database
                .SqlQuery<bool>($"select to_regclass('audit_logs') is not null as \"Value\"")
                .SingleAsync(cancellationToken))
        {
            return new(AdministratorOutcome.AuditNotReady);
        }

        var now = timeProvider.GetUtcNow();
        var before = target.Role;
        target.Role = change switch
        {
            AdministratorChange.Grant => MemberRoles.Admin,
            AdministratorChange.Revoke => target.AuthSource == AuthSources.Ldap
                ? MemberRoles.Employee
                : MemberRoles.Member,
            AdministratorChange.Promote => MemberRoles.SuperAdmin,
            _ => MemberRoles.Admin,
        };
        target.UpdatedAt = now;

        // 角色異動後既有登入一律失效：刷新安全戳記（ADR-0002）並撤銷全部 Session（ADR-0012）。
        target.SecurityStamp = Guid.NewGuid().ToString("N");
        await sessionStore.StageRevokeForMemberAsync(target.Id, exceptSessionId: null, cancellationToken);
        dbContext.OutboxMessages.Add(Notification(target.Email, actor.Email, change, now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var action = change switch
        {
            AdministratorChange.Grant => "admin.grant",
            AdministratorChange.Revoke => "admin.revoke",
            AdministratorChange.Promote => "super_admin.grant",
            _ => "super_admin.revoke",
        };
        var beforeJson = JsonSerializer.Serialize(new { role = before });
        var afterJson = JsonSerializer.Serialize(new { role = target.Role });
        var details = JsonSerializer.Serialize(new { email = target.Email, authSource = target.AuthSource });
        try
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                 insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
                 values ({now}, {actorId}, {clientIp}, {action}, 'member', {target.Id.ToString()}, cast({beforeJson} as jsonb), cast({afterJson} as jsonb), cast({details} as jsonb))
                 """,
                cancellationToken);
        }
        catch (DbException ex)
        {
            logger.LogError(ex, "管理員角色異動稽核紀錄寫入失敗（MemberId={MemberId}，Action={Action}）", target.Id, action);
            return new(AdministratorOutcome.AuditNotReady);
        }

        await transaction.CommitAsync(cancellationToken);

        return new(AdministratorOutcome.Success, AdministratorResponse.From(target));
    }

    private static AdministratorOutcome? Reject(AdministratorChange change, Member target) => change switch
    {
        AdministratorChange.Grant when MemberRoles.IsAdministrator(target.Role) => AdministratorOutcome.AlreadyAdministrator,
        AdministratorChange.Revoke when target.Role == MemberRoles.SuperAdmin => AdministratorOutcome.SuperAdministratorMustBeDemoted,
        AdministratorChange.Revoke when target.Role != MemberRoles.Admin => AdministratorOutcome.NotAdministrator,
        AdministratorChange.Promote when target.AuthSource == AuthSources.Ldap => AdministratorOutcome.EmployeeAccountNotAllowed,
        AdministratorChange.Promote when target.Role == MemberRoles.SuperAdmin => AdministratorOutcome.AlreadySuperAdministrator,
        AdministratorChange.Promote when target.Role != MemberRoles.Admin => AdministratorOutcome.NotAdministrator,
        AdministratorChange.Demote when target.Role != MemberRoles.SuperAdmin => AdministratorOutcome.NotSuperAdministrator,
        AdministratorChange.Grant or AdministratorChange.Promote when target.Status != MemberStatus.Active => AdministratorOutcome.MemberNotActive,
        _ => null,
    };

    private static OutboxMessage Notification(string toEmail, string actorEmail, AdministratorChange change, DateTimeOffset now)
    {
        var (subject, actor, action) = change switch
        {
            AdministratorChange.Grant => (GrantedSubject, "管理員", "將您指派為平台管理員"),
            AdministratorChange.Revoke => (RevokedSubject, "管理員", "撤銷了您的平台管理員權限"),
            AdministratorChange.Promote => (PromotedSubject, "超級管理員", "將您指派為超級管理員。首次使用管理功能前須啟用二階段驗證"),
            _ => (DemotedSubject, "超級管理員", "撤銷了您的超級管理員權限"),
        };
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = toEmail,
            Subject = subject,
            Body = $"{actor} {actorEmail} 於 {now:yyyy-MM-dd HH:mm} (UTC) {action}。"
                + "您的所有登入已失效，請重新登入。若您認為這是誤操作，請聯絡其他平台管理員。",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        };
    }
}
