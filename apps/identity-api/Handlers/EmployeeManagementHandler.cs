using System.Data.Common;
using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum EmployeeManagementOutcome
{
    Success,
    InvalidCurrentPassword,
    ActorNotAuthorized,
    MemberNotFound,
    NotLdapEmployee,
    EmailUnchanged,
    EmailInUse,
    CannotVoidEmail,
    AuditNotReady,
}

public sealed record EmployeeManagementResult<T>(
    EmployeeManagementOutcome Outcome,
    T? Response = default,
    EmailInUseOccupier? Occupier = null);

public sealed class EmployeeManagementHandler(
    IdentityApiDbContext dbContext,
    IDirectoryAccounts directoryAccounts,
    IConnectedAppRepository connectedApps,
    CreateEmployeeHandler createEmployeeHandler,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    LoginGuard loginGuard,
    PasswordReentryGuard passwordGuard,
    SecurityAudit securityAudit,
    ILogger<EmployeeManagementHandler> logger)
{
    public async Task<EmployeeManagementResult<ResetEmployeePasswordResponse>> ResetPasswordAsync(
        Guid actorId,
        ResetEmployeePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword, cancellationToken))
        {
            return new(EmployeeManagementOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveSuperAdminAsync(actorId, cancellationToken))
        {
            return new(EmployeeManagementOutcome.ActorNotAuthorized);
        }

        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {request.MemberId} for update", cancellationToken);
        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(EmployeeManagementOutcome.MemberNotFound);
        }

        if (target.AuthSource != AuthSources.Ldap)
        {
            return new(EmployeeManagementOutcome.NotLdapEmployee);
        }

        if (!await createEmployeeHandler.IsAuditReadyAsync(cancellationToken))
        {
            return new(EmployeeManagementOutcome.AuditNotReady);
        }

        var now = timeProvider.GetUtcNow();
        var temporaryPassword = CreateEmployeeHandler.GenerateTemporaryPassword();

        target.SecurityStamp = Guid.NewGuid().ToString("N");
        target.UpdatedAt = now;

        // Q4 + I7：先清 login_throttles 再撤銷權杖，與登入第二步鎖順序一致；清退避須在同一交易內。
        await loginGuard.ClearAsync(target.Id, CancellationToken.None);
        await RevokeAllAccessAndTokensAsync(target.Id, now, CancellationToken.None);

        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = target.Email,
            Subject = "管理員已重設您的員工密碼",
            Body = $"系統管理員已於 {now:yyyy-MM-dd HH:mm:ss} (UTC) 重設您的員工密碼。請使用管理員提供的一次性臨時密碼登入並設定新密碼。",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });

        await dbContext.SaveChangesAsync(CancellationToken.None);

        try
        {
            await securityAudit.WriteTargetAsync(
                dbContext,
                actorId,
                target.Id.ToString(),
                AuditActions.LdapPasswordReset,
                new { authSource = AuthSources.Ldap },
                CancellationToken.None);
        }
        catch (DbException)
        {
            return new(EmployeeManagementOutcome.AuditNotReady);
        }

        // I7：開始寫入 LDAP 後改用 CancellationToken.None，避免用戶端斷線留下半套。
        var changedAt = await directoryAccounts.SetPasswordAsync(target, temporaryPassword, mustChange: true, CancellationToken.None);
        target.PasswordChangedAt = changedAt ?? timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(CancellationToken.None);

        await transaction.CommitAsync(CancellationToken.None);
        return new(
            EmployeeManagementOutcome.Success,
            new ResetEmployeePasswordResponse(AdministratorResponse.From(target), temporaryPassword));
    }

    public async Task<EmployeeManagementResult<ChangeEmployeeEmailResponse>> ChangeEmailAsync(
        Guid actorId,
        ChangeEmployeeEmailRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword, cancellationToken))
        {
            return new(EmployeeManagementOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
        if (!await dbContext.IsActiveSuperAdminAsync(actorId, cancellationToken))
        {
            return new(EmployeeManagementOutcome.ActorNotAuthorized);
        }

        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {request.MemberId} for update", cancellationToken);
        var target = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == request.MemberId, cancellationToken);
        if (target is null)
        {
            return new(EmployeeManagementOutcome.MemberNotFound);
        }

        if (target.AuthSource != AuthSources.Ldap)
        {
            return new(EmployeeManagementOutcome.NotLdapEmployee);
        }

        if (!await createEmployeeHandler.IsAuditReadyAsync(cancellationToken))
        {
            return new(EmployeeManagementOutcome.AuditNotReady);
        }

        var newEmail = request.NewEmail.Trim();
        var loweredEmail = newEmail.ToLowerInvariant();
        if (string.Equals(target.Email, newEmail, StringComparison.OrdinalIgnoreCase))
        {
            return new(EmployeeManagementOutcome.EmailUnchanged);
        }

        await dbContext.Database.ExecuteSqlAsync($"select id from members where lower(email) = {loweredEmail} for update", cancellationToken);
        var existing = await dbContext.Members
            .Where(member => member.Email.ToLower() == loweredEmail)
            .OrderBy(member => member.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();
        if (request.ReleaseUnverifiedMemberId is { } releaseId)
        {
            if (existing is null
                || existing.Id != releaseId
                || existing.AuthSource != AuthSources.Database
                || existing.EmailVerifiedAt is not null
                || existing.Role != MemberRoles.Member)
            {
                return new(EmployeeManagementOutcome.CannotVoidEmail);
            }

            try
            {
                await createEmployeeHandler.VoidEmailAsync(actorId, existing, "employee_email_change", now, cancellationToken);
            }
            catch (AuditUnavailableException)
            {
                return new(EmployeeManagementOutcome.AuditNotReady);
            }
        }
        else if (existing is not null)
        {
            var occupier = existing.AuthSource == AuthSources.Ldap
                ? null
                : new EmailInUseOccupier(existing.Id, existing.Status, existing.Role, existing.EmailVerifiedAt is not null);
            return new(EmployeeManagementOutcome.EmailInUse, Occupier: occupier);
        }

        var oldEmail = target.Email;
        target.Email = newEmail;
        target.EmailVerifiedAt = null;
        target.SecurityStamp = Guid.NewGuid().ToString("N");
        target.UpdatedAt = now;

        await RevokeAllAccessAndTokensAsync(target.Id, now, CancellationToken.None);

        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = oldEmail,
            Subject = "您的員工帳號 Email 已被管理員變更",
            Body = $"系統管理員已於 {now:yyyy-MM-dd HH:mm:ss} (UTC) 變更您的員工帳號登入 Email。原有未使用的驗證連結已失效，如有疑問請聯繫管理員。",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });
        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = newEmail,
            Subject = "您的員工帳號已變更為此 Email",
            Body = $"系統管理員已於 {now:yyyy-MM-dd HH:mm:ss} (UTC) 將您的員工帳號登入 Email 變更為此信箱，請於登入後至會員中心完成 Email 驗證。",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });

        try
        {
            await dbContext.SaveChangesAsync(CancellationToken.None);

            try
            {
                // I8：member.email_change 的 details 只記 authSource，不記新舊 Email。
                await securityAudit.WriteTargetAsync(
                    dbContext,
                    actorId,
                    target.Id.ToString(),
                    AuditActions.EmailChange,
                    new { authSource = AuthSources.Ldap },
                    CancellationToken.None);
            }
            catch (DbException)
            {
                return new(EmployeeManagementOutcome.AuditNotReady);
            }

            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new(EmployeeManagementOutcome.EmailInUse);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new(EmployeeManagementOutcome.EmailInUse);
        }

        // I3：提交後重鎖列確認 Email 仍為本次目標值，再寫入 OpenLDAP；失敗由定期比對補寫。
        var directorySynced = await this.SyncMailToLdapAsync(target.Id, newEmail);
        return new(
            EmployeeManagementOutcome.Success,
            new ChangeEmployeeEmailResponse(AdministratorResponse.From(target), directorySynced));
    }

    private async Task<bool> SyncMailToLdapAsync(Guid memberId, string expectedEmail)
    {
        try
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(CancellationToken.None);
            await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for update", CancellationToken.None);
            var currentEmail = await dbContext.Members
                .AsNoTracking()
                .Where(m => m.Id == memberId)
                .Select(m => m.Email)
                .SingleOrDefaultAsync(CancellationToken.None);
            if (!string.Equals(currentEmail, expectedEmail, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            await directoryAccounts.UpdateMailAsync(memberId, expectedEmail, CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "修改員工 Email 已提交，但同步 OpenLDAP mail 失敗（MemberId={MemberId}），將由定期比對補寫。", memberId);
            return false;
        }
    }

    private async Task RevokeAllAccessAndTokensAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await sessionStore.StageRevokeForMemberAsync(memberId, exceptSessionId: null, cancellationToken);
        await dbContext.TrustedDevices.Where(device => device.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.VerificationTokens
            .Where(token => token.MemberId == memberId && token.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);
        await dbContext.EmailOtps
            .Where(otp => otp.MemberId == memberId && otp.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(otp => otp.UsedAt, now), cancellationToken);
        await connectedApps.RevokeAllTokensAsync(memberId, cancellationToken);
    }
}
