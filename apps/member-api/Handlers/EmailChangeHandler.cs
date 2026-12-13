using MemberApi.Contracts;
using MemberApi.Entities;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Handlers;

public enum RequestEmailChangeOutcome { Accepted, InvalidPassword, MemberNotActive, EmailUnchanged, EmailInUse, RateLimited }

public enum ConfirmEmailChangeOutcome { Confirmed, TokenNotFound, TokenExpiredOrUsed, MemberNotActive, EmailInUse }

public class EmailChangeHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    IConfiguration configuration)
{
    public const string ConfirmationSubject = "請確認您的新 Email";
    public const string ChangedNotificationSubject = "您的登入 Email 已變更";

    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    public async Task<RequestEmailChangeOutcome> RequestAsync(Guid memberId, RequestEmailChangeRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null || passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            return RequestEmailChangeOutcome.InvalidPassword;
        }

        if (member.Status != MemberStatus.Active)
        {
            return RequestEmailChangeOutcome.MemberNotActive;
        }

        if (request.NewEmail == member.Email)
        {
            return RequestEmailChangeOutcome.EmailUnchanged;
        }

        if (await memberRepository.FindByEmailAsync(request.NewEmail, cancellationToken) is not null)
        {
            return RequestEmailChangeOutcome.EmailInUse;
        }

        var now = timeProvider.GetUtcNow();
        var latest = await memberRepository.FindLatestVerificationTokenAsync(member.Id, VerificationTokenPurpose.EmailChange, cancellationToken);
        if (latest is not null && now - latest.CreatedAt < Cooldown)
        {
            return RequestEmailChangeOutcome.RateLimited;
        }

        // 同一會員同時只有一個有效的變更權杖。
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, now, cancellationToken);

        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.EmailChange,
            Payload = request.NewEmail,
            ExpiresAt = now + TokenLifetime,
            CreatedAt = now,
        });

        var publicBaseUrl = (configuration["Auth:PublicBaseUrl"] ?? "https://auth.1111.com.tw").TrimEnd('/');
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = request.NewEmail,
            Subject = ConfirmationSubject,
            Body = $"請點擊連結以確認將登入 Email 變更為此信箱（24 小時內有效）：{publicBaseUrl}/confirm-email-change?token={rawToken}",
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);

        return RequestEmailChangeOutcome.Accepted;
    }

    public async Task<(ConfirmEmailChangeOutcome Outcome, ConfirmEmailChangeResponse? Response)> ConfirmAsync(string rawToken, CancellationToken cancellationToken)
    {
        var token = await memberRepository.FindVerificationTokenByHashAsync(VerificationTokenHasher.Hash(rawToken), cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.EmailChange || token.Payload is null)
        {
            return (ConfirmEmailChangeOutcome.TokenNotFound, null);
        }

        var now = timeProvider.GetUtcNow();
        if (token.UsedAt is not null || token.ExpiresAt < now)
        {
            return (ConfirmEmailChangeOutcome.TokenExpiredOrUsed, null);
        }

        var member = token.Member!;
        if (member.Status != MemberStatus.Active)
        {
            return (ConfirmEmailChangeOutcome.MemberNotActive, null);
        }

        var newEmail = token.Payload;
        if (await memberRepository.FindByEmailAsync(newEmail, cancellationToken) is not null)
        {
            return (ConfirmEmailChangeOutcome.EmailInUse, null);
        }

        var oldEmail = member.Email;
        token.UsedAt = now;
        member.Email = newEmail;
        member.EmailVerifiedAt = now;
        member.UpdatedAt = now;

        // 舊信箱可能已被盜：寄到舊信箱、尚未使用的重設密碼權杖一併作廢。
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.PasswordReset, now, cancellationToken);
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = oldEmail,
            Subject = ChangedNotificationSubject,
            Body = $"您的登入 Email 已變更為 {Mask(newEmail)}。若不是您本人操作，請立即在仍登入的裝置變更密碼，並聯絡客服。",
            CreatedAt = now,
        });

        try
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // 並行確認同一個新 Email：唯一索引擋下後到者。
            return (ConfirmEmailChangeOutcome.EmailInUse, null);
        }

        return (ConfirmEmailChangeOutcome.Confirmed, new ConfirmEmailChangeResponse(member.Id, member.Email, "Email 已變更，請以新 Email 登入。"));
    }

    private static string Mask(string email)
    {
        var at = email.IndexOf('@');
        return $"{email[0]}***{email[at..]}";
    }
}
