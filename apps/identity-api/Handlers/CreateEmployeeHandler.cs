using System.Data.Common;
using System.Security.Cryptography;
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

public enum CreateEmployeeOutcome
{
    Success,
    InvalidCurrentPassword,
    ActorNotAuthorized,
    EmailInUse,
    CannotVoidEmail,
    AuditNotReady,
}

public sealed record CreateEmployeeResult(
    CreateEmployeeOutcome Outcome,
    CreateEmployeeResponse? Response = null,
    EmailInUseOccupier? Occupier = null);

public sealed class CreateEmployeeHandler(
    IdentityApiDbContext dbContext,
    IDirectoryAccounts directoryAccounts,
    IConnectedAppRepository connectedApps,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    PasswordReentryGuard passwordGuard,
    SecurityAudit securityAudit,
    ILogger<CreateEmployeeHandler> logger)
{
    private const string UpperChars = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string LowerChars = "abcdefghijkmnopqrstuvwxyz";
    private const string DigitChars = "23456789";
    private const string SymbolChars = "!@#$%^&*-_=+";
    private const string AllChars = UpperChars + LowerChars + DigitChars + SymbolChars;

    public async Task<CreateEmployeeResult> CreateAsync(
        Guid actorId,
        CreateEmployeeRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await dbContext.Members.SingleOrDefaultAsync(member => member.Id == actorId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(actor, request.CurrentPassword, cancellationToken))
        {
            return new CreateEmployeeResult(CreateEmployeeOutcome.InvalidCurrentPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        await dbContext.LockAdministratorRolesAsync(cancellationToken);
        if (!await dbContext.IsActiveSuperAdminAsync(actorId, cancellationToken))
        {
            return new CreateEmployeeResult(CreateEmployeeOutcome.ActorNotAuthorized);
        }

        if (!await this.IsAuditReadyAsync(cancellationToken))
        {
            return new CreateEmployeeResult(CreateEmployeeOutcome.AuditNotReady);
        }

        var email = request.Email.Trim();
        var loweredEmail = email.ToLowerInvariant();

        // 鎖定既有同 Email 資料列與指定作廢列，避免與驗證或重複建帳併發。
        await dbContext.Database.ExecuteSqlAsync(
            $"select id from members where lower(email) = {loweredEmail} for update",
            cancellationToken);

        var existing = await dbContext.Members
            .Where(member => member.Email.ToLower() == loweredEmail)
            .OrderBy(member => member.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();

        if (request.ReleaseUnverifiedMemberId is { } releaseId)
        {
            if (existing is null || existing.Id != releaseId)
            {
                return new CreateEmployeeResult(CreateEmployeeOutcome.CannotVoidEmail);
            }

            if (existing.AuthSource != AuthSources.Database
                || existing.EmailVerifiedAt is not null
                || existing.Role != MemberRoles.Member)
            {
                return new CreateEmployeeResult(CreateEmployeeOutcome.CannotVoidEmail);
            }

            try
            {
                await this.VoidEmailAsync(actorId, existing, "employee_create", now, cancellationToken);
            }
            catch (AuditUnavailableException)
            {
                return new CreateEmployeeResult(CreateEmployeeOutcome.AuditNotReady);
            }
        }
        else if (existing is not null)
        {
            var occupier = existing.AuthSource == AuthSources.Ldap
                ? null
                : new EmailInUseOccupier(existing.Id, existing.Status, existing.Role, existing.EmailVerifiedAt is not null);
            return new CreateEmployeeResult(CreateEmployeeOutcome.EmailInUse, Occupier: occupier);
        }

        var newMemberId = Guid.NewGuid();
        var temporaryPassword = GenerateTemporaryPassword();

        // §5.5：先寫 OpenLDAP（pwdReset=TRUE），再寫資料庫並提交；LDAP 逾時或讀回失敗、或資料庫失敗時皆補償刪除 LDAP 條目。
        var commitAttempted = false;
        try
        {
            var (entryUuid, changedAt) = await directoryAccounts.CreateEmployeeAsync(
                newMemberId, email, temporaryPassword, CancellationToken.None);

            var employee = new Member
            {
                Id = newMemberId,
                Email = email,
                DisplayName = request.DisplayName.Trim(),
                Status = MemberStatus.Active,
                Role = MemberRoles.Employee,
                AuthSource = AuthSources.Ldap,
                LdapEntryUuid = entryUuid,
                PasswordChangedAt = changedAt ?? now,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                EmailVerifiedAt = null,
                CreatedAt = now,
            };

            dbContext.Members.Add(employee);
            await dbContext.SaveChangesAsync(CancellationToken.None);
            try
            {
                await securityAudit.WriteTargetAsync(
                    dbContext,
                    actorId,
                    employee.Id.ToString(),
                    AuditActions.LdapCreate,
                    new { authSource = AuthSources.Ldap },
                    CancellationToken.None);
            }
            catch (DbException)
            {
                await this.CompensateLdapDeleteAsync(newMemberId, checkCommitted: false);
                return new CreateEmployeeResult(CreateEmployeeOutcome.AuditNotReady);
            }

            commitAttempted = true;
            await transaction.CommitAsync(CancellationToken.None);
            return new CreateEmployeeResult(
                CreateEmployeeOutcome.Success,
                new CreateEmployeeResponse(AdministratorResponse.From(employee), temporaryPassword));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await this.CompensateLdapDeleteAsync(newMemberId, checkCommitted: false);
            return new CreateEmployeeResult(CreateEmployeeOutcome.EmailInUse);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await this.CompensateLdapDeleteAsync(newMemberId, checkCommitted: false);
            return new CreateEmployeeResult(CreateEmployeeOutcome.EmailInUse);
        }
        catch (Exception)
        {
            await this.CompensateLdapDeleteAsync(newMemberId, checkCommitted: commitAttempted);
            throw;
        }
    }

    internal async Task VoidEmailAsync(Guid actorId, Member target, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var originalEmail = target.Email;
        target.Email = ReservedEmailDomains.VoidAddressFor(target.Id);
        target.SecurityStamp = Guid.NewGuid().ToString("N");
        target.UpdatedAt = now;

        await sessionStore.StageRevokeForMemberAsync(target.Id, exceptSessionId: null, cancellationToken);
        await dbContext.TrustedDevices.Where(device => device.MemberId == target.Id).ExecuteDeleteAsync(cancellationToken);
        await dbContext.VerificationTokens
            .Where(token => token.MemberId == target.Id && token.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);
        await dbContext.EmailOtps
            .Where(otp => otp.MemberId == target.Id && otp.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(otp => otp.UsedAt, now), cancellationToken);

        await connectedApps.RevokeAllGrantsAsync(target.Id, cancellationToken);

        try
        {
            await securityAudit.WriteTargetAsync(
                dbContext,
                actorId,
                target.Id.ToString(),
                AuditActions.EmailVoid,
                new { originalEmail, authSource = AuthSources.Database, reason },
                cancellationToken);
        }
        catch (DbException exception)
        {
            // 只有稽核寫不進去算「稽核未就緒」，其他資料庫錯誤照實往外拋。
            throw new AuditUnavailableException(exception);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task CompensateLdapDeleteAsync(Guid memberId, bool checkCommitted)
    {
        if (checkCommitted)
        {
            try
            {
                await using var checkScope = scopeFactory.CreateAsyncScope();
                var checkDb = checkScope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                if (await checkDb.Members.AsNoTracking().AnyAsync(member => member.Id == memberId, CancellationToken.None))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "無法確認會員 {MemberId} 是否已提交，將略過自動補償刪除，交由定期比對處理。", memberId);
                return;
            }
        }

        try
        {
            await directoryAccounts.DeleteEntryAsync(memberId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "補償刪除 OpenLDAP 孤兒條目失敗（MemberId={MemberId}），須由定期比對清理。", memberId);
        }
    }

    // 刻意指定 public.，不併入 AuditLogsTableExistsAsync：search_path 非預設時兩者結果不同（#216）。
    internal async Task<bool> IsAuditReadyAsync(CancellationToken cancellationToken)
    {
        var table = await dbContext.Database
            .SqlQuery<string?>($"select to_regclass('public.audit_logs')::text as \"Value\"")
            .SingleAsync(cancellationToken);
        return table is not null;
    }

    internal static string GenerateTemporaryPassword()
    {
        Span<char> chars = stackalloc char[16];
        chars[0] = UpperChars[RandomNumberGenerator.GetInt32(UpperChars.Length)];
        chars[1] = LowerChars[RandomNumberGenerator.GetInt32(LowerChars.Length)];
        chars[2] = DigitChars[RandomNumberGenerator.GetInt32(DigitChars.Length)];
        chars[3] = SymbolChars[RandomNumberGenerator.GetInt32(SymbolChars.Length)];
        for (var i = 4; i < chars.Length; i++)
        {
            chars[i] = AllChars[RandomNumberGenerator.GetInt32(AllChars.Length)];
        }

        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }
}
