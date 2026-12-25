using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum CompleteRegistrationOutcome
{
    Completed,
    TokenNotFound,
    TokenExpiredOrUsed,
    EmailAlreadyActive,
}

public record CompleteRegistrationResult(CompleteRegistrationOutcome Outcome, CompleteRegistrationResponse? Response);

public class CompleteRegistrationHandler(
    IMemberRepository memberRepository,
    IdentityApiDbContext dbContext,
    IPasswordHasher<Member> passwordHasher,
    LoginGuard loginGuard,
    TimeProvider timeProvider)
{
    public async Task<CompleteRegistrationResult> CompleteAsync(CompleteRegistrationRequest request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var tokenHash = VerificationTokenHasher.Hash(request.VerificationToken);
        var token = await dbContext.RegistrationTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (token is null)
        {
            return new CompleteRegistrationResult(CompleteRegistrationOutcome.TokenNotFound, null);
        }

        if (token.UsedAt is not null || token.ExpiresAt < now)
        {
            return new CompleteRegistrationResult(CompleteRegistrationOutcome.TokenExpiredOrUsed, null);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Q1：先鎖會員列再核銷權杖（鎖順序：會員列 → registration_tokens），避免與 forgot／register 併發死結。
        var loweredTokenEmail = token.Email.ToLowerInvariant();
        await dbContext.Database.ExecuteSqlAsync(
            $"select id from members where lower(email) = {loweredTokenEmail} for update",
            cancellationToken);

        var consumed = await dbContext.RegistrationTokens
            .Where(t => t.Id == token.Id && t.UsedAt == null && t.ExpiresAt >= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (consumed == 0)
        {
            return new CompleteRegistrationResult(CompleteRegistrationOutcome.TokenExpiredOrUsed, null);
        }

        var existingMember = await memberRepository.FindByEmailIgnoreCaseAsync(token.Email, cancellationToken);
        if (existingMember is not null && (existingMember.Status != MemberStatus.Pending || existingMember.AuthSource == AuthSources.Ldap))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new CompleteRegistrationResult(CompleteRegistrationOutcome.EmailAlreadyActive, null);
        }

        string? phoneToSave = null;
        if (!string.IsNullOrWhiteSpace(request.PhoneNumber)
            && await memberRepository.FindByPhoneAsync(request.PhoneNumber, cancellationToken) is null)
        {
            phoneToSave = request.PhoneNumber;
        }

        Member member;
        if (existingMember is null)
        {
            member = new Member
            {
                Id = Guid.NewGuid(),
                Email = token.Email,
                DisplayName = request.DisplayName,
                PasswordHash = string.Empty,
                PhoneNumber = phoneToSave,
                Status = MemberStatus.Active,
                EmailVerifiedAt = now,
                PasswordChangedAt = now,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = now,
            };
            member.PasswordHash = passwordHasher.HashPassword(member, request.Password);
            memberRepository.AddMember(member);
        }
        else
        {
            // 存量 Pending 會員原地啟用：保留原 Id、覆寫本人設定的憑據與手機（未填清空），並清除舊驗證權杖與登入退避。
            member = existingMember;
            member.Email = token.Email;
            member.DisplayName = request.DisplayName;
            member.PhoneNumber = phoneToSave;
            member.PhoneVerifiedAt = null;
            member.PasswordHash = passwordHasher.HashPassword(member, request.Password);
            member.Status = MemberStatus.Active;
            member.EmailVerifiedAt = now;
            member.PasswordChangedAt = now;
            member.SecurityStamp = Guid.NewGuid().ToString("N");

            await dbContext.VerificationTokens
                .Where(t => t.MemberId == member.Id && t.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.UsedAt, now), cancellationToken);
            await loginGuard.ClearAsync(member.Id, cancellationToken);
        }

        try
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return new CompleteRegistrationResult(CompleteRegistrationOutcome.EmailAlreadyActive, null);
        }

        var response = new CompleteRegistrationResponse(
            member.Id,
            member.Email,
            MemberStatus.Active,
            "註冊完成，會員身分已啟用，現在可登入使用。");

        return new CompleteRegistrationResult(CompleteRegistrationOutcome.Completed, response);
    }
}
