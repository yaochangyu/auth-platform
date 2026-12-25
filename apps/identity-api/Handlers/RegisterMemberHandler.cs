using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public class RegisterMemberHandler(
    IMemberRepository memberRepository,
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider,
    IConfiguration? configuration = null)
{
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    public async Task RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var cooldownCutoff = now - CooldownDuration;
        var emailHash = ForgotPasswordHandler.HashEmail(request.Email);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var accepted = await TryAcquireRegistrationCooldownAsync(dbContext, emailHash, now, cancellationToken);
        if (!accepted)
        {
            return;
        }

        var existingMember = await memberRepository.FindByEmailIgnoreCaseAsync(request.Email, cancellationToken);
        var publicBaseUrl = (configuration?["Auth:PublicBaseUrl"] ?? "https://auth.1111.com.tw").TrimEnd('/');

        if (existingMember is null || existingMember.Status == MemberStatus.Pending)
        {
            await IssueVerificationEmailAsync(dbContext, memberRepository, request.Email, publicBaseUrl, now, cancellationToken);
        }
        else
        {
            // 既有帳號（Active、Suspended 或 LDAP 員工）一律寄出相同的通知信，不含 token 且不洩漏狀態。
            memberRepository.AddOutboxMessage(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = existingMember.Email,
                Subject = "您已有帳號",
                Body = $"您已於本平台擁有帳號，請前往登入：{publicBaseUrl}/login 。若忘記密碼，請前往重設：{publicBaseUrl}/forgot-password 。",
                CreatedAt = now,
            });
        }

        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task<bool> TryAcquireRegistrationCooldownAsync(
        IdentityApiDbContext dbContext,
        string emailHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var cooldownCutoff = now - CooldownDuration;
        // 先判定冷卻再查會員。單一敘述的原子判定：併發只有一筆受理，被拒絕的請求不延長冷卻。
        var accepted = await dbContext.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO registration_cooldowns AS c (email_hash, requested_at) VALUES ({emailHash}, {now})
             ON CONFLICT (email_hash) DO UPDATE SET requested_at = excluded.requested_at
             WHERE c.requested_at <= {cooldownCutoff}
             """,
            cancellationToken);
        return accepted > 0;
    }

    internal static async Task IssueVerificationEmailAsync(
        IdentityApiDbContext dbContext,
        IMemberRepository memberRepository,
        string recipientEmail,
        string publicBaseUrl,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = recipientEmail.ToLowerInvariant();
        await dbContext.RegistrationTokens
            .Where(token => token.Email.ToLower() == normalizedEmail && token.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);

        var rawToken = VerificationTokenGenerator.Generate();
        dbContext.RegistrationTokens.Add(new RegistrationToken
        {
            Id = Guid.NewGuid(),
            Email = recipientEmail,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            ExpiresAt = now + TokenLifetime,
            CreatedAt = now,
        });

        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = recipientEmail,
            Subject = "請驗證您的會員信箱",
            Body = $"請點擊連結以驗證您的信箱：{publicBaseUrl}/register/complete?token={rawToken}",
            CreatedAt = now,
        });
    }
}
