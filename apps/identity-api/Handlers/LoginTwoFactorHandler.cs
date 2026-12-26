using IdentityApi.Domain;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum LoginTwoFactorOutcome
{
    Success,
    InvalidChallenge,
    InvalidCode,
    EmailOtpNotEnabled,
    RateLimited,
    PasswordExpired,
}

public record LoginTwoFactorResult(LoginTwoFactorOutcome Outcome, Member? Member = null, LoginResponse? Response = null, int? RetryAfterSeconds = null, string? TrustedDeviceToken = null, string? ChangeToken = null, bool ViaSocial = false, string? Trigger = null);

// ADR-0012：登入第二步。票證有效才比對第二因子；退避與帳號累計與密碼登入共用（LoginGuard）。
public class LoginTwoFactorHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    TwoFactorHandler twoFactorHandler,
    EmailOtpHandler emailOtpHandler,
    TimeProvider timeProvider,
    LoginGuard loginGuard,
    LoginAttemptRecorder loginAttemptRecorder,
    ExpiredPasswordHandler expiredPassword)
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    public const string MethodName = "two-factor";
    public const string RecoveryUsedSubject = "已使用復原碼登入";

    // 登入寄碼：票證有效、不在等待或暫停中、已綁定 Email 驗證碼才寄；寄碼不消耗票證，也不計失敗次數。
    public async Task<LoginTwoFactorResult> SendEmailOtpAsync(string challengeToken, CancellationToken cancellationToken)
    {
        var resolved = await this.ResolveAsync(challengeToken, cancellationToken);
        if (resolved is null)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        var (_, member) = resolved.Value;
        await loginGuard.EnsureSecondFactorAllowedAsync(member.Id, cancellationToken);

        if (!(await twoFactorHandler.EnabledMethodsAsync(member.Id, cancellationToken)).EmailOtp)
        {
            return new(LoginTwoFactorOutcome.EmailOtpNotEnabled, member);
        }

        var retryAfter = await emailOtpHandler.SendAsync(member, cancellationToken);
        return retryAfter is null ? new(LoginTwoFactorOutcome.Success, member) : new(LoginTwoFactorOutcome.RateLimited, member, RetryAfterSeconds: retryAfter);
    }

    public async Task<LoginTwoFactorResult> CompleteAsync(TwoFactorLoginRequest request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var resolved = await this.ResolveAsync(request.ChallengeToken, cancellationToken);
        if (resolved is null)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        var (token, member) = resolved.Value;

        var verified = await loginGuard.SecondFactorAsync(
            member.Id,
            MethodName,
            // 並行的另一個請求可能剛讓帳號停用並作廢票證：取得列鎖後重新確認。
            () => dbContext.VerificationTokens.AnyAsync(candidate => candidate.Id == token.Id && candidate.UsedAt == null, cancellationToken),
            async () => await twoFactorHandler.ConsumeForLoginAsync(member.Id, request.Code, request.RecoveryCode, request.EmailCode, now, cancellationToken) == true,
            cancellationToken);
        if (verified != true)
        {
            return verified is null ? new(LoginTwoFactorOutcome.InvalidChallenge) : new(LoginTwoFactorOutcome.InvalidCode, member);
        }

        // 票證只能成功使用一次：條件式更新，並行的兩個請求只有一個能完成登入。
        var ticketUsed = await dbContext.VerificationTokens
            .Where(candidate => candidate.Id == token.Id && candidate.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.UsedAt, now), cancellationToken);
        if (ticketUsed == 0)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        if (!string.IsNullOrEmpty(request.RecoveryCode))
        {
            var remaining = await dbContext.RecoveryCodes.CountAsync(code => code.MemberId == member.Id && code.UsedAt == null, cancellationToken);
            memberRepository.AddOutboxMessage(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = member.Email,
                Subject = RecoveryUsedSubject,
                Body = $"您的帳號剛剛使用復原碼完成登入，剩餘 {remaining} 組復原碼。若不是您本人操作，請立即變更密碼並重新產生復原碼。",
                CreatedAt = now,
                MaxRetries = OutboxMessage.NotificationMaxRetries,
            });
        }

        var expiresAt = PasswordPolicy.ExpiresAt(member);
        if (!token.ViaSocial && (token.PasswordResetRequired || PasswordPolicy.IsExpired(expiresAt, now)))
        {
            // 第二因子已通過才回到期；不建立 Session 與信任裝置。
            await memberRepository.SaveChangesAsync(cancellationToken);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.PasswordExpired, null, cancellationToken, MethodName);
            var changeToken = await expiredPassword.IssueAsync(member, token.Payload, cancellationToken);
            return new(
                LoginTwoFactorOutcome.PasswordExpired,
                member,
                new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, token.Payload),
                ChangeToken: changeToken,
                Trigger: token.PasswordResetRequired ? "reset" : null);
        }

        string? trustedDeviceToken = null;
        if (request.TrustDevice)
        {
            trustedDeviceToken = VerificationTokenGenerator.Generate();
            memberRepository.AddTrustedDevice(new TrustedDevice
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                TokenHash = VerificationTokenHasher.Hash(trustedDeviceToken),
                CreatedAt = now,
                ExpiresAt = now + TrustedDeviceCookie.Lifetime,
            });
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse(
            member.Id, member.Email, member.DisplayName, member.Status, token.Payload,
            !token.ViaSocial && PasswordPolicy.IsExpiringSoon(expiresAt, now) ? expiresAt : null);
        return new(LoginTwoFactorOutcome.Success, member, response, TrustedDeviceToken: trustedDeviceToken, ViaSocial: token.ViaSocial);
    }

    // 票證有效（存在、登入用途、未用、未逾時）且會員仍是 Active 並仍啟用 2FA，才回傳票證與會員。
    private async Task<(VerificationToken Token, Member Member)?> ResolveAsync(string challengeToken, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = await memberRepository.FindVerificationTokenByHashAsync(VerificationTokenHasher.Hash(challengeToken), cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.TwoFactorChallenge || token.UsedAt is not null || token.ExpiresAt <= now)
        {
            return null;
        }

        var member = await memberRepository.FindByIdAsync(token.MemberId, cancellationToken);
        if (member is null || member.Status != MemberStatus.Active || !await twoFactorHandler.IsEnabledAsync(member.Id, cancellationToken))
        {
            return null;
        }

        return (token, member);
    }
}
