using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class LoginHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    LoginAttemptRecorder loginAttemptRecorder,
    LoginChallengeIssuer challengeIssuer)
{
    public async Task<LoginResult> LoginAsync(LoginRequest request, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        var member = request.Email.Contains('@')
            ? await memberRepository.FindByEmailAsync(request.Email, cancellationToken)
            : await memberRepository.FindByPhoneAsync(request.Email, cancellationToken);

        if (member is null)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        var now = timeProvider.GetUtcNow();

        // 鎖定判斷、比對密碼、失敗計數在同一個列鎖內完成：並行的大量嘗試不可能超過鎖定門檻的猜測次數。
        var attempt = await memberRepository.AttemptPasswordAsync(
            member.Id,
            () => member.PasswordHash is { Length: > 0 } hash && passwordHasher.VerifyHashedPassword(member, hash, request.Password) != PasswordVerificationResult.Failed,
            now,
            cancellationToken);
        member.ApplyLockout(attempt.Lockout);
        if (attempt.Outcome == PasswordAttemptOutcome.Locked)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken);
            return new LoginResult(LoginOutcome.AccountLocked, null, member, attempt.Lockout.FailedLoginAttempts, attempt.Lockout.LockoutEndAt);
        }

        if (attempt.Outcome == PasswordAttemptOutcome.Failed)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.InvalidPassword, null, cancellationToken);

            if (LoginLockoutPolicy.IsLocked(attempt.Lockout, now))
            {
                return new LoginResult(LoginOutcome.AccountLocked, null, member, attempt.Lockout.FailedLoginAttempts, attempt.Lockout.LockoutEndAt);
            }

            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        // 已啟用 2FA 時，密碼正確不能歸零失敗計數（否則可用正確密碼反覆重置，無限猜第二因子）；改在第二步成功後歸零。
        var secondFactor = await challengeIssuer.EvaluateAsync(member, trustedDeviceToken, cancellationToken);
        var trusted = secondFactor.Trusted;
        var hasTwoFactor = secondFactor.Required;
        if (!hasTwoFactor)
        {
            member.ApplyLockout(LoginLockoutPolicy.Cleared);
        }

        if (member.Status == MemberStatus.Pending)
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberNotActive, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberPending, null, member);
        }

        if (member.Status == MemberStatus.Suspended)
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberSuspended, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberSuspended, null, member);
        }

        if (hasTwoFactor)
        {
            var challenge = await challengeIssuer.IssueAsync(member, request.ReturnUrl, secondFactor, cancellationToken);
            return new LoginResult(LoginOutcome.TwoFactorRequired, null, member, Challenge: challenge);
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, request.ReturnUrl);
        return new LoginResult(LoginOutcome.Success, response, member, ViaTrustedDevice: trusted);
    }
}
