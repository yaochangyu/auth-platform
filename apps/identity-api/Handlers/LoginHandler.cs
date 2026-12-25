using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class LoginHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    ICredentialVerifier credentialVerifier,
    LoginGuard loginGuard,
    LoginAttemptRecorder loginAttemptRecorder,
    LoginChallengeIssuer challengeIssuer,
    ExpiredPasswordHandler expiredPassword,
    LdapMirrorSync ldapMirrorSync,
    SecurityAudit audit,
    TimeProvider timeProvider)
{
    // 找不到會員或沒有密碼時仍比對一次，回應時間才分辨不出帳號是否存在。
    private static string? dummyHash;

    public async Task<LoginResult> LoginAsync(LoginRequest request, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        var member = request.Email.Contains('@')
            ? await memberRepository.FindByEmailAsync(request.Email, cancellationToken)
            : await memberRepository.FindByPhoneAsync(request.Email, cancellationToken);

        var secondFactor = member is null ? null : await challengeIssuer.EvaluateAsync(member, trustedDeviceToken, cancellationToken);
        CredentialVerificationResult? verificationResult = null;
        var pendingWithValidPassword = false;

        // 已啟用 2FA 時，密碼正確不能歸零（否則可用正確密碼反覆重置，無限猜第二因子）；改在第二步成功後歸零。
        var verified = await loginGuard.PasswordAsync(
            member is null ? LoginSubject.Unknown(request.Email) : LoginSubject.Member(member.Id),
            "password",
            async () =>
            {
                if (member is null)
                {
                    var hash = dummyHash ??= passwordHasher.HashPassword(null!, Guid.NewGuid().ToString("N"));
                    passwordHasher.VerifyHashedPassword(null!, hash, request.Password);
                    return false;
                }

                var result = await credentialVerifier.VerifyAsync(member, request.Password, cancellationToken);
                if (result.DriftDetected)
                {
                    await audit.WriteIndependentAsync(
                        member.Id,
                        AuditActions.LdapDrift,
                        new { reason = "entry_uuid_mismatch", authSource = member.AuthSource },
                        cancellationToken);
                    return false;
                }

                // Pending 會員先比對雜湊再拒絕，才會計入退避且回應與帳密錯誤完全一致。
                if (result.Succeeded && member.Status == MemberStatus.Pending)
                {
                    pendingWithValidPassword = true;
                    return false;
                }

                verificationResult = result;
                return result.Succeeded;
            },
            secondFactor is not { Required: true },
            cancellationToken,
            () => pendingWithValidPassword ? LoginFailureReasons.MemberNotActive : null);
        if (!verified || member is null || secondFactor is null)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        if (member.Status == MemberStatus.Suspended)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberSuspended, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberSuspended, null, member);
        }

        var passwordResetRequired = false;
        if (member.AuthSource == AuthSources.Ldap && verificationResult?.State is { } state)
        {
            passwordResetRequired = state.PasswordResetRequired;
            if (!await ldapMirrorSync.SyncAsync(member, state, cancellationToken))
            {
                var reason = member.Status == MemberStatus.Suspended
                    ? LoginFailureReasons.MemberSuspended
                    : LoginFailureReasons.MemberNotActive;
                await loginAttemptRecorder.RecordAsync(member.Id, reason, null, cancellationToken);
                return new LoginResult(
                    member.Status == MemberStatus.Suspended ? LoginOutcome.MemberSuspended : LoginOutcome.InvalidCredentials,
                    null,
                    member);
            }
        }

        if (secondFactor.Required)
        {
            var challenge = await challengeIssuer.IssueAsync(member, request.ReturnUrl, secondFactor, cancellationToken, passwordResetRequired: passwordResetRequired);
            return new LoginResult(LoginOutcome.TwoFactorRequired, null, member, Challenge: challenge);
        }

        var now = timeProvider.GetUtcNow();
        var expiresAt = PasswordPolicy.ExpiresAt(member);
        if (passwordResetRequired || PasswordPolicy.IsExpired(expiresAt, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.PasswordExpired, null, cancellationToken, secondFactor.Trusted ? "trusted-device" : "password");
            var changeToken = await expiredPassword.IssueAsync(member, request.ReturnUrl, cancellationToken);
            return new LoginResult(
                LoginOutcome.PasswordExpired,
                new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, request.ReturnUrl),
                member,
                ChangeToken: changeToken,
                Trigger: passwordResetRequired ? "reset" : null);
        }

        var response = new LoginResponse(
            member.Id, member.Email, member.DisplayName, member.Status, request.ReturnUrl,
            PasswordPolicy.IsExpiringSoon(expiresAt, now) ? expiresAt : null);
        return new LoginResult(LoginOutcome.Success, response, member, ViaTrustedDevice: secondFactor.Trusted);
    }
}
