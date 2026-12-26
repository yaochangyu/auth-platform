using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum RequestEmailChangeOutcome { Accepted, InvalidPassword, MemberNotActive, EmailUnchanged, EmailInUse, RateLimited, SecondFactorRequired, InvalidSecondFactor, EmployeeAccountNotAllowed }

public enum ConfirmEmailChangeOutcome { Confirmed, TokenNotFound, TokenExpiredOrUsed, MemberNotActive, EmailInUse }

public class EmailChangeHandler(
    IMemberRepository memberRepository,
    IdentityApiDbContext dbContext,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    IConfiguration configuration,
    TwoFactorHandler twoFactorHandler,
    EmailOtpHandler emailOtpHandler,
    PasswordReentryGuard passwordGuard,
    SessionStore sessionStore)
{
    public const string ConfirmationSubject = "請確認您的新 Email";
    public const string ChangedNotificationSubject = "您的登入 Email 已變更";

    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    public async Task<RequestEmailChangeOutcome> RequestAsync(Guid memberId, Guid? currentSessionId, RequestEmailChangeRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return RequestEmailChangeOutcome.InvalidPassword;
        }

        // #125 §5.9：LDAP 員工（含 LDAP 來源之 admin）禁止自行變更 Email，驗密碼前即拒絕。
        if (member.AuthSource == AuthSources.Ldap)
        {
            return RequestEmailChangeOutcome.EmployeeAccountNotAllowed;
        }

        var now = timeProvider.GetUtcNow();

        // 先做不消耗第二因子的檢查，避免復原碼、TOTP 區間、Email 驗證碼白白作廢。
        if (member.Status != MemberStatus.Active)
        {
            return RequestEmailChangeOutcome.MemberNotActive;
        }

        // D3：只改自己 Email 的大小寫視為相同。
        if (string.Equals(request.NewEmail, member.Email, StringComparison.OrdinalIgnoreCase))
        {
            return RequestEmailChangeOutcome.EmailUnchanged;
        }

        var latest = await memberRepository.FindLatestVerificationTokenAsync(member.Id, VerificationTokenPurpose.EmailChange, cancellationToken);
        if (latest is not null && now - latest.CreatedAt < Cooldown)
        {
            return RequestEmailChangeOutcome.RateLimited;
        }

        // 已啟用 2FA 時，除密碼外還要通過第二因子（與登入密碼錯誤、關閉 2FA 共用退避與累計）。
        // 這一步在改信箱之前，Email 驗證碼寄到「目前」信箱，所以僅憑密碼無法把驗證碼轉到他人信箱。
        var secondFactorVerified = false;
        if (await twoFactorHandler.IsEnabledAsync(memberId, cancellationToken))
        {
            if (string.IsNullOrEmpty(request.Code) && string.IsNullOrEmpty(request.RecoveryCode) && string.IsNullOrEmpty(request.EmailCode))
            {
                return !await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken)
                    ? RequestEmailChangeOutcome.InvalidPassword
                    : RequestEmailChangeOutcome.SecondFactorRequired;
            }

            var (verified, _) = await twoFactorHandler.VerifySecondFactorAsync(
                memberId, new SecondFactorRequest(request.CurrentPassword, request.Code, request.RecoveryCode, request.EmailCode), SecondFactorTarget.Any, cancellationToken);
            switch (verified)
            {
                case TwoFactorOutcome.Success:
                    secondFactorVerified = true;
                    break;
                case TwoFactorOutcome.InvalidCode:
                    return RequestEmailChangeOutcome.InvalidSecondFactor;
                case TwoFactorOutcome.NotEnabled:
                    // 並行關閉了 2FA：視為密碼已驗證（VerifySecondFactorAsync 先驗密碼），照未啟用流程繼續。
                    break;
                default:
                    return RequestEmailChangeOutcome.InvalidPassword;
            }
        }
        else if (!await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return RequestEmailChangeOutcome.InvalidPassword;
        }

        // 必須在密碼／第二因子驗證之後開交易（LoginGuard 自開交易且失敗計數需獨立提交），
        // 鎖住會員列後再重載會員狀態與 SecurityStamp、重查 Session、冷卻與 2FA 狀態，
        // 避免並行申請、改密碼／重設密碼、登出所有裝置或啟用 2FA 產生競態。
        var originalSecurityStamp = member.SecurityStamp;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {member.Id} for no key update", cancellationToken);

        await dbContext.Entry(member).ReloadAsync(cancellationToken);
        if (member.SecurityStamp != originalSecurityStamp)
        {
            return RequestEmailChangeOutcome.InvalidPassword;
        }

        if (member.Status != MemberStatus.Active)
        {
            return RequestEmailChangeOutcome.MemberNotActive;
        }

        if (currentSessionId is { } sid && await sessionStore.CheckAsync(sid, member.Id, cancellationToken) == SessionCheck.Invalid)
        {
            return RequestEmailChangeOutcome.InvalidPassword;
        }

        latest = await memberRepository.FindLatestVerificationTokenAsync(member.Id, VerificationTokenPurpose.EmailChange, cancellationToken);
        if (latest is not null && now - latest.CreatedAt < Cooldown)
        {
            return RequestEmailChangeOutcome.RateLimited;
        }

        if (!secondFactorVerified && await twoFactorHandler.IsEnabledAsync(memberId, cancellationToken))
        {
            return RequestEmailChangeOutcome.SecondFactorRequired;
        }

        if (await memberRepository.FindByEmailIgnoreCaseAsync(request.NewEmail, cancellationToken) is not null)
        {
            return RequestEmailChangeOutcome.EmailInUse;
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
        await transaction.CommitAsync(cancellationToken);

        return RequestEmailChangeOutcome.Accepted;
    }

    public async Task<(ConfirmEmailChangeOutcome Outcome, ConfirmEmailChangeResponse? Response)> ConfirmAsync(string rawToken, CancellationToken cancellationToken)
    {
        var tokenHash = VerificationTokenHasher.Hash(rawToken);
        var tokenMeta = await dbContext.VerificationTokens
            .AsNoTracking()
            .Where(t => t.TokenHash == tokenHash)
            .Select(t => new { t.MemberId, t.Purpose })
            .SingleOrDefaultAsync(cancellationToken);
        if (tokenMeta is null || tokenMeta.Purpose != VerificationTokenPurpose.EmailChange)
        {
            return (ConfirmEmailChangeOutcome.TokenNotFound, null);
        }

        // 鎖住會員列後才讀權杖：並行確認的後到者要看到前一個的結果。
        // 用 no key update：啟用 Email 驗證碼先鎖 email_otps 再新增參照會員的列，for update 會擋外鍵檢查而互鎖。
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {tokenMeta.MemberId} for no key update", cancellationToken);

        var token = await memberRepository.FindVerificationTokenByHashAsync(tokenHash, cancellationToken);
        if (token?.Payload is null)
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
        if (await memberRepository.FindByEmailIgnoreCaseAsync(newEmail, cancellationToken) is not null)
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
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });

        try
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 驗證碼列被並行刪除：可能是另一個請求用掉了權杖，也可能只是清除 Worker，以資料庫現況區分。
            if (!await memberRepository.IsVerificationTokenUsedAsync(token.Id, cancellationToken))
            {
                throw;
            }

            return (ConfirmEmailChangeOutcome.TokenExpiredOrUsed, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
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
