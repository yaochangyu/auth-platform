using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using IdentityApi.Validators;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum FirstAdminOutcome
{
    Created,
    Closed,
    TokenInvalid,
    NotReady,
    WeakPassword,
    CredentialsInvalid,
    Suspended,
    EmployeeAccountNotAllowed,
}

public record FirstAdminResult(FirstAdminOutcome Outcome, CreateFirstAdminResponse? Response = null, ValidationResult? Validation = null);

// 首次啟動建立第一位超級管理員（#107、#123）。退避與停用由 LoginGuard 丟例外，全域 Filter 轉成 429／403。
public class FirstAdminSetupHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    SetupToken setupToken,
    SessionStore sessionStore,
    PasswordReentryGuard passwordGuard)
{
    public async Task<bool> IsRequiredAsync(CancellationToken cancellationToken) =>
        setupToken.Value is not null && !await this.AnySuperAdminAsync(cancellationToken);

    public async Task<FirstAdminResult> CreateAsync(CreateFirstAdminRequest request, string clientIp, CancellationToken cancellationToken)
    {
        if (!await this.IsRequiredAsync(cancellationToken))
        {
            return new(FirstAdminOutcome.Closed);
        }

        // 權杖驗證通過前不得讀寫任何會員資料。
        if (!setupToken.Matches(request.Token))
        {
            // 確認需要設定之後，另一請求可能已完成建立並作廢權杖：此時是設定已關閉，不是權杖錯誤（#167）。
            return new(setupToken.Value is null ? FirstAdminOutcome.Closed : FirstAdminOutcome.TokenInvalid);
        }

        // audit_logs 由 admin-api 的 migration 建立；尚未建立時不建立任何資料。
        if (!await dbContext.Database
                .SqlQuery<bool>($"select to_regclass('audit_logs') is not null as \"Value\"")
                .SingleAsync(cancellationToken))
        {
            return new(FirstAdminOutcome.NotReady);
        }

        // Email 不分大小寫視為同一會員（lower(email) 已為唯一索引）。
        var email = request.Email.ToLowerInvariant();
        var member = await dbContext.Members
            .Where(candidate => candidate.Email.ToLower() == email)
            .OrderByDescending(candidate => candidate.Email == request.Email)
            .ThenBy(candidate => candidate.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (member is null)
        {
            var validator = new InlineValidator<CreateFirstAdminRequest>();
            validator.RuleFor(candidate => candidate.Password).MustBeStrongPassword();
            var validation = await validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
            {
                return new(FirstAdminOutcome.WeakPassword, Validation: validation);
            }
        }
        // #125 §5.11：LDAP 員工帳號不可升級為超級管理員（驗密碼前即拒絕，不計失敗）。
        else if (member.AuthSource == AuthSources.Ldap)
        {
            return new(FirstAdminOutcome.EmployeeAccountNotAllowed);
        }
        // 與登入共用退避、累計與成功歸零（PasswordReentryGuard）；它自帶交易，不可包在建立管理員的交易內。
        // 社群登入會員沒有密碼：不可直接升級，也不計入失敗次數（不讓 guard 回 password-not-set）。
        else if (string.IsNullOrEmpty(member.PasswordHash) || !await passwordGuard.VerifyAsync(member, request.Password, cancellationToken))
        {
            return new(FirstAdminOutcome.CredentialsInvalid);
        }

        return await this.CommitAsync(member, request, clientIp, cancellationToken);
    }

    private async Task<FirstAdminResult> CommitAsync(Member? member, CreateFirstAdminRequest request, string clientIp, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 併發請求在此排隊，取得鎖後重新確認仍沒有超級管理員：只有一個請求能成功。
        await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('first-admin-setup'))", cancellationToken);
        if (await this.AnySuperAdminAsync(cancellationToken))
        {
            return new(FirstAdminOutcome.Closed);
        }

        var now = timeProvider.GetUtcNow();
        var promoted = member is not null;
        if (member is null)
        {
            member = new Member
            {
                Id = Guid.NewGuid(),
                Email = request.Email,
                DisplayName = request.DisplayName,
                Status = MemberStatus.Active,
                EmailVerifiedAt = now,
                Role = MemberRoles.SuperAdmin,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = now,
            };
            member.PasswordHash = passwordHasher.HashPassword(member, request.Password);
            member.PasswordChangedAt = now;
            memberRepository.AddMember(member);
        }
        else
        {
            await dbContext.Entry(member).ReloadAsync(cancellationToken);
            if (member.Status == MemberStatus.Suspended)
            {
                return new(FirstAdminOutcome.Suspended);
            }

            member.Role = MemberRoles.SuperAdmin;
            member.Status = MemberStatus.Active;
            member.EmailVerifiedAt ??= now;
            member.UpdatedAt = now;

            // 權限提升後既有登入一律失效：刷新安全戳記（ADR-0002）並撤銷全部 Session（ADR-0012）。
            member.SecurityStamp = Guid.NewGuid().ToString("N");
            await sessionStore.StageRevokeForMemberAsync(member.Id, exceptSessionId: null, cancellationToken);
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        var details = JsonSerializer.Serialize(new { email = member.Email, method = promoted ? "promoted" : "created" });
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, details_json)
             values ({now}, {member.Id}, {clientIp}, 'admin.bootstrap', 'member', {member.Id.ToString()}, cast({details} as jsonb))
             """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        setupToken.Invalidate();

        return new(FirstAdminOutcome.Created, new CreateFirstAdminResponse(member.Id, member.Email, promoted));
    }

    private Task<bool> AnySuperAdminAsync(CancellationToken cancellationToken) =>
        dbContext.Members.AnyAsync(member => member.Role == MemberRoles.SuperAdmin, cancellationToken);
}
