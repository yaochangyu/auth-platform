using IdentityApi.Contracts;
using IdentityApi.Domain;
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
    Locked,
    EmailOtpNotEnabled,
    RateLimited,
}

public record LoginTwoFactorResult(LoginTwoFactorOutcome Outcome, Member? Member = null, LoginResponse? Response = null, LoginLockoutState? Lockout = null, int? RetryAfterSeconds = null, string? TrustedDeviceToken = null);

// ADR-0012：登入第二步。票證有效才比對第二因子；失敗計數以會員為單位，與密碼登入共用。
public class LoginTwoFactorHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    TwoFactorHandler twoFactorHandler,
    EmailOtpHandler emailOtpHandler,
    TimeProvider timeProvider,
    LoginAttemptRecorder loginAttemptRecorder)
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    public const string MethodName = "two-factor";
    public const string RecoveryUsedSubject = "已使用復原碼登入";

    // 登入寄碼：票證有效、未鎖定、已綁定 Email 驗證碼才寄；寄碼不消耗票證，也不計失敗次數。
    public async Task<LoginTwoFactorResult> SendEmailOtpAsync(string challengeToken, CancellationToken cancellationToken)
    {
        var resolved = await this.ResolveAsync(challengeToken, cancellationToken);
        if (resolved is null)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        var (_, member) = resolved.Value;
        if (LoginLockoutPolicy.IsLocked(member.Lockout, timeProvider.GetUtcNow()))
        {
            return new(LoginTwoFactorOutcome.Locked, member, Lockout: member.Lockout);
        }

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

        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken, MethodName);
            return new(LoginTwoFactorOutcome.Locked, member, Lockout: member.Lockout);
        }

        // 鎖定判斷、驗證、計數在同一把列鎖內完成：並行猜測不會超過鎖定門檻（#89）。
        var attempt = await memberRepository.AttemptSecondFactorAsync(
            member.Id,
            async () => await twoFactorHandler.ConsumeForLoginAsync(member.Id, request.Code, request.RecoveryCode, request.EmailCode, now, cancellationToken) == true,
            now,
            cancellationToken);
        if (attempt.Outcome != PasswordAttemptOutcome.Verified)
        {
            member.ApplyLockout(attempt.Lockout);
            await loginAttemptRecorder.RecordAsync(
                member.Id,
                attempt.Outcome == PasswordAttemptOutcome.Locked ? LoginFailureReasons.AccountLocked : LoginFailureReasons.InvalidSecondFactor,
                null,
                cancellationToken,
                MethodName);
            return LoginLockoutPolicy.IsLocked(attempt.Lockout, now)
                ? new(LoginTwoFactorOutcome.Locked, member, Lockout: attempt.Lockout)
                : new(LoginTwoFactorOutcome.InvalidCode, member);
        }

        // 票證只能成功使用一次：條件式更新，並行的兩個請求只有一個能完成登入。
        var ticketUsed = await dbContext.VerificationTokens
            .Where(candidate => candidate.Id == token.Id && candidate.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.UsedAt, now), cancellationToken);
        if (ticketUsed == 0)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        member.ApplyLockout(LoginLockoutPolicy.Cleared);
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
            });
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

        return new(LoginTwoFactorOutcome.Success, member, new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, token.Payload), TrustedDeviceToken: trustedDeviceToken);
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
