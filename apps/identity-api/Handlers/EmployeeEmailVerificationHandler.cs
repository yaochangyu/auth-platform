using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum EmployeeEmailVerificationOutcome
{
    Success,
    MemberNotFound,
    NotEmployee,
    AlreadyVerified,
    TooManyRequests,
}

public sealed record EmployeeEmailVerificationResult(
    EmployeeEmailVerificationOutcome Outcome,
    int? RetryAfterSeconds = null);

// D17 + D18：從 MemberController 抽至 Handler，並以會員列鎖確保 60 秒冷卻判斷具原子性。
public sealed class EmployeeEmailVerificationHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    TimeProvider timeProvider,
    IConfiguration configuration)
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

    public async Task<EmployeeEmailVerificationResult> SendAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for update", cancellationToken);

        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return new(EmployeeEmailVerificationOutcome.MemberNotFound);
        }

        if (member.AuthSource != AuthSources.Ldap)
        {
            return new(EmployeeEmailVerificationOutcome.NotEmployee);
        }

        if (member.EmailVerifiedAt is not null)
        {
            return new(EmployeeEmailVerificationOutcome.AlreadyVerified);
        }

        var now = timeProvider.GetUtcNow();
        var latest = await memberRepository.FindLatestVerificationTokenAsync(
            member.Id,
            VerificationTokenPurpose.EmployeeEmailVerification,
            cancellationToken);
        if (latest is not null && now - latest.CreatedAt < Cooldown)
        {
            var retryAfter = Math.Max(1, (int)Math.Ceiling((Cooldown - (now - latest.CreatedAt)).TotalSeconds));
            return new(EmployeeEmailVerificationOutcome.TooManyRequests, retryAfter);
        }

        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmployeeEmailVerification, now, cancellationToken);
        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.EmployeeEmailVerification,
            ExpiresAt = now + TimeSpan.FromHours(24),
            CreatedAt = now,
        });

        var publicBaseUrl = (configuration["Auth:PublicBaseUrl"] ?? "https://auth.1111.com.tw").TrimEnd('/');
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = "請驗證您的員工信箱",
            Body = $"請點擊連結驗證您的公司信箱（24 小時內有效）：{publicBaseUrl}/verify-email?token={rawToken}",
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(EmployeeEmailVerificationOutcome.Success);
    }
}
