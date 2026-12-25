using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 社群登入建立的會員沒有密碼：需要「目前密碼」的操作一律要求先設定密碼（400），不計入失敗次數、不觸發退避。
public class PasswordNotSetException() : Exception("會員尚未設定密碼，請先設定密碼");

// LDAP 帳號資料庫鏡像已到期時，敏感操作不連 LDAP、不計失敗，直接回 403 password-expired（§5.4）。
public class PasswordExpiredReentryException() : Exception(PasswordExpiryGuard.ErrorTitle);

// 已登入會員的「重新輸入密碼」：與登入共用同一組退避與帳號累計（LoginGuard），避免握有 Session 的人無限次猜密碼。
public class PasswordReentryGuard(
    ICredentialVerifier credentialVerifier,
    IdentityApiDbContext dbContext,
    LoginGuard loginGuard,
    LdapMirrorSync ldapMirrorSync,
    SecurityAudit audit,
    TimeProvider timeProvider)
{
    public const string ReentryMethod = "reentry";

    public async Task<bool> VerifyAsync([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Member? member, string password, CancellationToken cancellationToken)
    {
        if (member is null)
        {
            return false;
        }

        if (!member.HasPassword)
        {
            throw new PasswordNotSetException();
        }

        if (member.AuthSource == AuthSources.Ldap
            && PasswordPolicy.IsExpired(PasswordPolicy.ExpiresAt(member), timeProvider.GetUtcNow()))
        {
            throw new PasswordExpiredReentryException();
        }

        // 與登入一致：沒有啟用 2FA 時密碼正確即歸零；已啟用 2FA 則不歸零（否則可用正確密碼反覆重置，無限猜第二因子）。
        var hasSecondFactor = await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == member.Id && c.EnabledAt != null, cancellationToken)
            || await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == member.Id, cancellationToken);

        DirectoryPasswordState? ldapState = null;
        var verified = await loginGuard.PasswordAsync(
            LoginSubject.Member(member.Id),
            ReentryMethod,
            async () =>
            {
                var result = await credentialVerifier.VerifyAsync(member, password, cancellationToken);
                if (result.DriftDetected)
                {
                    await audit.WriteIndependentAsync(
                        member.Id,
                        AuditActions.LdapDrift,
                        new { reason = "entry_uuid_mismatch", authSource = member.AuthSource },
                        cancellationToken);
                    return false;
                }

                ldapState = result.State;
                return result.Succeeded;
            },
            !hasSecondFactor,
            cancellationToken);

        if (verified && member.AuthSource == AuthSources.Ldap && ldapState is { } state)
        {
            return await ldapMirrorSync.SyncAsync(member, state, cancellationToken);
        }

        return verified;
    }
}
