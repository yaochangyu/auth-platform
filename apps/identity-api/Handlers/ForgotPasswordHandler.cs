using System.Security.Cryptography;
using System.Text;
using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public class ForgotPasswordHandler(
    IMemberRepository memberRepository,
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider,
    IConfiguration? configuration = null)
{
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(15);

    public async Task<ForgotPasswordOutcome> HandleAsync(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        // 冷卻時間取應用程式時鐘（測試以假時鐘控制）；多實例的時鐘偏差只會讓冷卻略長或略短。
        var now = timeProvider.GetUtcNow();
        var cooldownCutoff = now - CooldownDuration;
        var emailHash = HashEmail(request.Email);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 先判定冷卻再查會員。單一敘述的原子判定：併發只有一筆受理，被拒絕的請求不延長冷卻。
        var accepted = await dbContext.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO password_reset_cooldowns AS c (email_hash, requested_at) VALUES ({emailHash}, {now})
             ON CONFLICT (email_hash) DO UPDATE SET requested_at = excluded.requested_at
             WHERE c.requested_at <= {cooldownCutoff}
             """,
            cancellationToken);
        if (accepted == 0)
        {
            return ForgotPasswordOutcome.RateLimited;
        }

        var member = await memberRepository.FindByEmailIgnoreCaseAsync(request.Email, cancellationToken);
        if (member is null)
        {
            // 隱私防護：查無會員時不寫權杖、不寄信，只保留冷卻紀錄
            await transaction.CommitAsync(cancellationToken);
            return ForgotPasswordOutcome.Accepted;
        }

        // D1：須在會員列鎖之前取得註冊冷卻（鎖順序：冷卻 → 會員列 → registration_tokens），避免與 register 併發死結。
        var canIssueRegistration = member.Status != MemberStatus.Pending || member.AuthSource == AuthSources.Ldap
            || await RegisterMemberHandler.TryAcquireRegistrationCooldownAsync(dbContext, emailHash, now, cancellationToken);

        // D3：先鎖會員列並重查 Email，避免與作廢 Email 併發時產生有效的重設權杖並寄往原信箱。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {member.Id} for update", cancellationToken);
        await dbContext.Entry(member).ReloadAsync(cancellationToken);
        if (!string.Equals(member.Email, request.Email, StringComparison.OrdinalIgnoreCase)
            || ReservedEmailDomains.IsVoidInvalid(member.Email))
        {
            await transaction.CommitAsync(cancellationToken);
            return ForgotPasswordOutcome.Accepted;
        }

        // #125 §5.6：LDAP 員工帳號不連 LDAP，以資料庫鏡像判斷；僅 Active 且已到期時寄重設權杖，其餘寄「請洽管理員重設」。
        if (member.AuthSource == AuthSources.Ldap
            && (member.Status != MemberStatus.Active || !PasswordPolicy.IsExpired(PasswordPolicy.ExpiresAt(member), now)))
        {
            memberRepository.AddOutboxMessage(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = member.Email,
                Subject = "重設您的密碼",
                Body = "員工帳號非密碼到期狀態不開放自助重設密碼，請洽管理員重設。",
                CreatedAt = now,
                MaxRetries = OutboxMessage.NotificationMaxRetries,
            });
            await memberRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ForgotPasswordOutcome.Accepted;
        }

        var publicBaseUrl = (configuration?["Auth:PublicBaseUrl"] ?? "https://auth.1111.com.tw").TrimEnd('/');

        // #156：存量 Pending 會員改寄註冊驗證信（置於 LDAP 分支之後），與 register 共用 60 秒冷卻；冷卻中靜默不寄仍回 200 並提交忘記密碼冷卻。
        if (member.Status == MemberStatus.Pending)
        {
            if (canIssueRegistration)
            {
                await RegisterMemberHandler.IssueRegistrationVerificationAsync(dbContext, member.Email, publicBaseUrl, now, cancellationToken);
                await memberRepository.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return ForgotPasswordOutcome.Accepted;
        }

        // 每個會員同時僅維持單一有效重設密碼權杖，重新申請時作廢既有未使用權杖
        var activeTokens = await memberRepository.FindActiveVerificationTokensAsync(member.Id, VerificationTokenPurpose.PasswordReset, cancellationToken);
        foreach (var activeToken in activeTokens)
        {
            activeToken.UsedAt = now;
        }

        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.PasswordReset,
            ExpiresAt = now + TokenLifetime,
            CreatedAt = now,
        });

        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = "重設您的密碼",
            Body = $"請點擊連結以重設您的密碼：{publicBaseUrl}/reset-password?token={rawToken}",
            CreatedAt = now,
        });

        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ForgotPasswordOutcome.Accepted;
    }

    public static string HashEmail(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.ToLowerInvariant())));
}
