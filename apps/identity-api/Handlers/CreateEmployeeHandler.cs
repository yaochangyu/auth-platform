using System.Security.Cryptography;
using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OpenIddict.Abstractions;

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
    AuthServerDbContext authDbContext,
    IDirectoryAccounts directoryAccounts,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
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

        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('administrator-roles'))", cancellationToken);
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

            await this.VoidEmailAsync(actorId, existing, now, cancellationToken);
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

        // §5.5：先寫 OpenLDAP（pwdReset=TRUE），再寫資料庫並提交；資料庫失敗時補償刪除 LDAP 條目。
        var (entryUuid, changedAt) = await directoryAccounts.CreateEmployeeAsync(
            newMemberId, email, temporaryPassword, CancellationToken.None);

        var commitAttempted = false;
        try
        {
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
            await securityAudit.WriteTargetAsync(
                dbContext,
                actorId,
                employee.Id.ToString(),
                AuditActions.LdapCreate,
                new { authSource = AuthSources.Ldap },
                CancellationToken.None);

            commitAttempted = true;
            await transaction.CommitAsync(CancellationToken.None);
            return new CreateEmployeeResult(
                CreateEmployeeOutcome.Success,
                new CreateEmployeeResponse(AdministratorResponse.From(employee), temporaryPassword));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            await this.CompensateLdapDeleteAsync(newMemberId, checkCommitted: false);
            return new CreateEmployeeResult(CreateEmployeeOutcome.AuditNotReady);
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

    private async Task VoidEmailAsync(Guid actorId, Member target, DateTimeOffset now, CancellationToken cancellationToken)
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

        await this.InCurrentTransactionAsync(async () =>
        {
            await tokens.RevokeBySubjectAsync(target.Id.ToString(), cancellationToken);
            await authorizations.RevokeBySubjectAsync(target.Id.ToString(), cancellationToken);
        }, cancellationToken);

        await securityAudit.WriteTargetAsync(
            dbContext,
            actorId,
            target.Id.ToString(),
            AuditActions.EmailVoid,
            new { originalEmail, reason = "employee_create" },
            cancellationToken);
    }

    private async Task InCurrentTransactionAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("必須在 IdentityApiDbContext 的交易內執行");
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

    private async Task<bool> IsAuditReadyAsync(CancellationToken cancellationToken)
    {
        var table = await dbContext.Database
            .SqlQuery<string?>($"select to_regclass('public.audit_logs')::text as \"Value\"")
            .SingleAsync(cancellationToken);
        return table is not null;
    }

    private static string GenerateTemporaryPassword()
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
