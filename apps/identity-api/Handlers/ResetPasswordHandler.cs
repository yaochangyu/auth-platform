using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class ResetPasswordHandler(IMemberRepository memberRepository, TimeProvider timeProvider, PasswordChanger passwordChanger, LoginGuard loginGuard)
{
    public async Task<ResetPasswordOutcome> HandleAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var tokenHash = VerificationTokenHasher.Hash(request.VerificationToken);
        var token = await memberRepository.FindVerificationTokenByHashAsync(tokenHash, cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.PasswordReset)
        {
            return ResetPasswordOutcome.TokenNotFound;
        }

        if (token.UsedAt is not null || token.ExpiresAt < timeProvider.GetUtcNow())
        {
            return ResetPasswordOutcome.TokenExpiredOrUsed;
        }

        var member = token.Member!;
        try
        {
            // ADR-0012：重設密碼撤銷該會員全部 Session（含行動端）。
            await passwordChanger.ApplyAsync(
                member, request.NewPassword, exceptSessionId: null, consume: token, AuditActions.PasswordReset, new { }, cancellationToken);
        }
        catch (PasswordTokenConsumedException)
        {
            return ResetPasswordOutcome.TokenExpiredOrUsed;
        }

        await loginGuard.ClearAsync(member.Id, cancellationToken);

        return ResetPasswordOutcome.Success;
    }
}
