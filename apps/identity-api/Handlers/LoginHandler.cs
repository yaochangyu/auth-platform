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
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    IConnectedAppRepository connectedApps,
    IPasswordHasher<Member> passwordHasher,
    ICredentialVerifier credentialVerifier,
    LoginGuard loginGuard,
    LoginAttemptRecorder loginAttemptRecorder,
    LoginChallengeIssuer challengeIssuer,
    ExpiredPasswordHandler expiredPassword,
    SessionStore sessionStore,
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

                verificationResult = result;
                return result.Succeeded;
            },
            secondFactor is not { Required: true },
            cancellationToken);
        if (!verified || member is null || secondFactor is null)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        if (member.Status == MemberStatus.Pending)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberNotActive, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberPending, null, member);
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
            await this.SyncLdapMirrorAsync(member, state, cancellationToken);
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

    private async Task SyncLdapMirrorAsync(Member member, DirectoryPasswordState state, CancellationToken cancellationToken)
    {
        if (state.PasswordChangedAt is not { } ldapChangedAt)
        {
            return;
        }

        if (member.PasswordChangedAt is null)
        {
            member.PasswordChangedAt = ldapChangedAt;
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        // D1：LDAP 的 pwdChangedTime 比鏡像新時，補撤銷舊 Session 與 Token、輪替戳記並記 ldap.drift。
        if (ldapChangedAt > member.PasswordChangedAt)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            member.PasswordChangedAt = ldapChangedAt;
            member.SecurityStamp = Guid.NewGuid().ToString("N");
            await sessionStore.StageRevokeForMemberAsync(member.Id, null, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await audit.WriteIndependentAsync(
                member.Id,
                AuditActions.LdapDrift,
                new { reason = "pwd_changed_time_newer", authSource = member.AuthSource },
                cancellationToken);
        }
    }
}
