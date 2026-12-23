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
    InvalidCurrentPassword,
    ActorNotAdministrator,
    MemberNotFound,
    AlreadyAdministrator,
    MemberNotActive,
    NotAdministrator,
    AuditNotReady,
}

public record AdministratorResult(AdministratorOutcome Outcome, AdministratorResponse? Member = null);

// 管理員的清單、指派與撤銷（#111）。鎖定中丟 AccountLockedException，由全域 Filter 轉成 423。
public class AdministratorHandler(
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    PasswordReentryGuard passwordGuard)
{
    public const string GrantedSubject = "您已被指派為平台管理員";
    public const string RevokedSubject = "您的平台管理員權限已撤銷";

    public async Task<AdministratorListResponse> ListAsync(CancellationToken cancellationToken) =>
        await ToListAsync(dbContext.Members.Where(member => member.Role == AdministratorAccess.Role), cancellationToken);

    // Email 不分大小寫；唯一索引區分大小寫，僅大小寫不同的帳號全部回傳，指派時以 memberId 指定。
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
        Guid actorId, AdministratorChangeRequest request, bool grant, string clientIp, CancellationToken cancellationToken)
    {
        if (!grant && request.MemberId == actorId)
        {
            return new(AdministratorOutcome.CannotRevokeSelf);
        }

        // 密碼驗證在查對象之前；它自帶交易，不可包在下面的交易內。
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword!, cancellationToken))
        {
            return new(AdministratorOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 所有角色異動排隊，取得鎖後重新確認操作者仍是管理員：撤銷自己又被禁止，因此至少會留下操作者一位。
        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveAdministratorAsync(actorId, cancellationToken))
        {
            return new(AdministratorOutcome.ActorNotAdministrator);
        }

        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(AdministratorOutcome.MemberNotFound);
        }

        var isAdministrator = target.Role == AdministratorAccess.Role;
        if (grant && isAdministrator)
        {
            return new(AdministratorOutcome.AlreadyAdministrator);
        }

        if (grant && target.Status != MemberStatus.Active)
        {
            return new(AdministratorOutcome.MemberNotActive);
        }

        if (!grant && !isAdministrator)
        {
            return new(AdministratorOutcome.NotAdministrator);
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
        target.Role = grant ? AdministratorAccess.Role : "member";
        target.UpdatedAt = now;

        // 角色異動後既有登入一律失效：刷新安全戳記（ADR-0002）並撤銷全部 Session（ADR-0012）。
        target.SecurityStamp = Guid.NewGuid().ToString("N");
        await sessionStore.StageRevokeForMemberAsync(target.Id, exceptSessionId: null, cancellationToken);
        dbContext.OutboxMessages.Add(Notification(target.Email, actor.Email, grant, now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var action = grant ? "admin.grant" : "admin.revoke";
        var beforeJson = JsonSerializer.Serialize(new { role = before });
        var afterJson = JsonSerializer.Serialize(new { role = target.Role });
        var details = JsonSerializer.Serialize(new { email = target.Email });
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
             values ({now}, {actorId}, {clientIp}, {action}, 'member', {target.Id.ToString()}, cast({beforeJson} as jsonb), cast({afterJson} as jsonb), cast({details} as jsonb))
             """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(AdministratorOutcome.Success, AdministratorResponse.From(target));
    }

    private static OutboxMessage Notification(string toEmail, string actorEmail, bool grant, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        ToEmail = toEmail,
        Subject = grant ? GrantedSubject : RevokedSubject,
        Body = $"管理員 {actorEmail} 於 {now:yyyy-MM-dd HH:mm} (UTC) {(grant ? "將您指派為平台管理員" : "撤銷了您的平台管理員權限")}。"
            + "您的所有登入已失效，請重新登入。若您認為這是誤操作，請聯絡其他平台管理員。",
        CreatedAt = now,
    };
}
