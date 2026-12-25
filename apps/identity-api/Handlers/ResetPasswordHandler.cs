using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;

namespace IdentityApi.Handlers;

public class ResetPasswordHandler(
    IMemberRepository memberRepository,
    IDirectoryAccounts directoryAccounts,
    TimeProvider timeProvider,
    PasswordChanger passwordChanger,
    LoginGuard loginGuard,
    SecurityAudit audit)
{
    public async Task<ResetPasswordOutcome> HandleAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var tokenHash = VerificationTokenHasher.Hash(request.VerificationToken);
        var token = await memberRepository.FindVerificationTokenByHashAsync(tokenHash, cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.PasswordReset)
        {
            return ResetPasswordOutcome.TokenNotFound;
        }

        var now = timeProvider.GetUtcNow();
        if (token.UsedAt is not null || token.ExpiresAt < now)
        {
            return ResetPasswordOutcome.TokenExpiredOrUsed;
        }

        var member = token.Member!;
        if (member.AuthSource == AuthSources.Ldap)
        {
            if (member.Status != MemberStatus.Active)
            {
                return ResetPasswordOutcome.TokenExpiredOrUsed;
            }

            // §5.6：持權杖重設時必須讀取 LDAP 現值確認仍符合到期條件；目錄故障拋出 503，權杖不核銷。
            var state = await directoryAccounts.ReadStateAsync(member, cancellationToken);
            if (state.EntryUuid != member.LdapEntryUuid)
            {
                await audit.WriteIndependentAsync(
                    member.Id,
                    AuditActions.LdapDrift,
                    new { reason = "entry_uuid_mismatch", authSource = member.AuthSource },
                    cancellationToken);
                return ResetPasswordOutcome.TokenExpiredOrUsed;
            }

            if (state.PasswordResetRequired
                || state.EndTime is not null
                || state.PasswordChangedAt is not { } changedAt
                || !PasswordPolicy.IsExpired(changedAt + PasswordPolicy.MaxAge, now))
            {
                return ResetPasswordOutcome.TokenExpiredOrUsed;
            }
        }

        try
        {
            // ADR-0012：重設密碼撤銷該會員全部 Session（含行動端）；§5.6：員工尚未驗證 Email 時，重設成功即視為已驗證。
            await passwordChanger.ApplyAsync(
                member,
                null,
                request.NewPassword,
                exceptSessionId: null,
                consume: token,
                AuditActions.PasswordReset,
                new { authSource = member.AuthSource },
                cancellationToken,
                verifyEmail: member.AuthSource == AuthSources.Ldap);
        }
        catch (PasswordTokenConsumedException)
        {
            return ResetPasswordOutcome.TokenExpiredOrUsed;
        }

        await loginGuard.ClearAsync(member.Id, cancellationToken);

        return ResetPasswordOutcome.Success;
    }
}
