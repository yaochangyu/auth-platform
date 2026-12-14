using MemberApi.Contracts;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.AspNetCore.Identity;

namespace MemberApi.Handlers;

public class LoginHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    LoginAttemptRecorder loginAttemptRecorder,
    TwoFactorHandler twoFactorHandler)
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

        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken);
            return new LoginResult(LoginOutcome.AccountLocked, null, member, member.FailedLoginAttempts, member.LockoutEndAt);
        }

        var passwordVerified = passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.Password) != PasswordVerificationResult.Failed;
        if (!passwordVerified)
        {
            var lockout = (await memberRepository.RegisterFailedLoginAsync(member.Id, now, cancellationToken))!;
            member.ApplyLockout(lockout);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.InvalidPassword, null, cancellationToken);

            if (LoginLockoutPolicy.IsLocked(lockout, now))
            {
                return new LoginResult(LoginOutcome.AccountLocked, null, member, lockout.FailedLoginAttempts, lockout.LockoutEndAt);
            }

            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        // 已啟用 2FA 時，密碼正確不能歸零失敗計數（否則可用正確密碼反覆重置，無限猜第二因子）；改在第二步成功後歸零。
        var (hasTotp, hasEmailOtp) = await twoFactorHandler.EnabledMethodsAsync(member.Id, cancellationToken);
        // 帶著有效的信任裝置 Cookie（屬於這位會員、未過期、未被清除）視同沒有啟用 2FA。
        var trusted = (hasTotp || hasEmailOtp) && !string.IsNullOrEmpty(trustedDeviceToken)
            && await memberRepository.IsTrustedDeviceAsync(member.Id, VerificationTokenHasher.Hash(trustedDeviceToken), now, cancellationToken);
        var hasTwoFactor = (hasTotp || hasEmailOtp) && !trusted;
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
            // 同一會員同時只有一張有效票證；票證只存雜湊，綁定會員與回跳目標（Payload）。
            await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.TwoFactorChallenge, now, cancellationToken);
            var rawToken = VerificationTokenGenerator.Generate();
            memberRepository.AddVerificationToken(new VerificationToken
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                TokenHash = VerificationTokenHasher.Hash(rawToken),
                Purpose = VerificationTokenPurpose.TwoFactorChallenge,
                Payload = request.ReturnUrl,
                ExpiresAt = now + LoginTwoFactorHandler.ChallengeLifetime,
                CreatedAt = now,
            });
            await memberRepository.SaveChangesAsync(cancellationToken);

            string[] methods = [.. hasTotp ? new[] { "totp" } : [], .. hasEmailOtp ? new[] { "email-otp" } : [], "recovery-code"];
            var challenge = new TwoFactorChallengeResponse(true, rawToken, (int)LoginTwoFactorHandler.ChallengeLifetime.TotalSeconds, methods, hasTotp ? "totp" : "email-otp");
            return new LoginResult(LoginOutcome.TwoFactorRequired, null, member, Challenge: challenge);
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, request.ReturnUrl);
        return new LoginResult(LoginOutcome.Success, response, member, ViaTrustedDevice: trusted);
    }
}
