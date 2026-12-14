using MemberApi.Contracts;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Handlers;

public enum RequestEmailChangeOutcome { Accepted, InvalidPassword, MemberNotActive, EmailUnchanged, EmailInUse, RateLimited, SecondFactorRequired, InvalidSecondFactor, Locked }

public enum ConfirmEmailChangeOutcome { Confirmed, TokenNotFound, TokenExpiredOrUsed, MemberNotActive, EmailInUse }

public class EmailChangeHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    IConfiguration configuration,
    TwoFactorHandler twoFactorHandler,
    EmailOtpHandler emailOtpHandler)
{
    public const string ConfirmationSubject = "請確認您的新 Email";
    public const string ChangedNotificationSubject = "您的登入 Email 已變更";

    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    public async Task<(RequestEmailChangeOutcome Outcome, LoginLockoutState? Lockout)> RequestAsync(Guid memberId, RequestEmailChangeRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return (RequestEmailChangeOutcome.InvalidPassword, null);
        }

        var now = timeProvider.GetUtcNow();

        // 先做不消耗第二因子的檢查，避免復原碼、TOTP 區間、Email 驗證碼白白作廢。
        if (member.Status != MemberStatus.Active)
        {
            return (RequestEmailChangeOutcome.MemberNotActive, null);
        }

        if (request.NewEmail == member.Email)
        {
            return (RequestEmailChangeOutcome.EmailUnchanged, null);
        }

        var latest = await memberRepository.FindLatestVerificationTokenAsync(member.Id, VerificationTokenPurpose.EmailChange, cancellationToken);
        if (latest is not null && now - latest.CreatedAt < Cooldown)
        {
            return (RequestEmailChangeOutcome.RateLimited, null);
        }

        // 已啟用 2FA 時，除密碼外還要通過第二因子（與登入密碼錯誤、關閉 2FA 共用鎖定計數）。
        // 這一步在改信箱之前，Email 驗證碼寄到「目前」信箱，所以僅憑密碼無法把驗證碼轉到他人信箱。
        if (await twoFactorHandler.IsEnabledAsync(memberId, cancellationToken))
        {
            if (string.IsNullOrEmpty(request.Code) && string.IsNullOrEmpty(request.RecoveryCode) && string.IsNullOrEmpty(request.EmailCode))
            {
                if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
                {
                    return (RequestEmailChangeOutcome.Locked, member.Lockout);
                }

                return passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed
                    ? (RequestEmailChangeOutcome.InvalidPassword, null)
                    : (RequestEmailChangeOutcome.SecondFactorRequired, null);
            }

            var (verified, _, lockout) = await twoFactorHandler.VerifySecondFactorAsync(
                memberId, new SecondFactorRequest(request.CurrentPassword, request.Code, request.RecoveryCode, request.EmailCode), SecondFactorTarget.Any, cancellationToken);
            switch (verified)
            {
                case TwoFactorOutcome.Success:
                    member.ApplyLockout(LoginLockoutPolicy.Cleared);
                    break;
                case TwoFactorOutcome.Locked:
                    return (RequestEmailChangeOutcome.Locked, lockout);
                case TwoFactorOutcome.InvalidCode:
                    return (RequestEmailChangeOutcome.InvalidSecondFactor, null);
                case TwoFactorOutcome.NotEnabled:
                    // 並行關閉了 2FA：視為密碼已驗證（VerifySecondFactorAsync 先驗密碼），照未啟用流程繼續。
                    break;
                default:
                    return (RequestEmailChangeOutcome.InvalidPassword, null);
            }
        }
        else if (passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            return (RequestEmailChangeOutcome.InvalidPassword, null);
        }

        if (await memberRepository.FindByEmailAsync(request.NewEmail, cancellationToken) is not null)
        {
            return (RequestEmailChangeOutcome.EmailInUse, null);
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

        return (RequestEmailChangeOutcome.Accepted, null);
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
        // 已寄到舊信箱、尚未使用的 Email 二階段驗證碼一併作廢。
        await emailOtpHandler.StageDiscardAsync(member.Id, cancellationToken);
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
