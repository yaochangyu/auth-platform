using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class ResetPasswordHandler(IMemberRepository memberRepository, IConnectedAppRepository connectedApps, IPasswordHasher<Member> passwordHasher, TimeProvider timeProvider, SessionStore sessionStore, LoginGuard loginGuard)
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

        token.UsedAt = now;
        member.PasswordHash = passwordHasher.HashPassword(member, request.NewPassword);

        // ADR-0002：刷新安全戳記，Cookie 驗證中介層比對此值時會發現不一致，使所有歷史裝置的 Session 立即失效
        member.SecurityStamp = Guid.NewGuid().ToString("N");

        // ADR-0012：重設密碼撤銷該會員全部 Session（含行動端），與密碼、戳記變更同一次 SaveChanges 提交。
        await sessionStore.StageRevokeForMemberAsync(member.Id, exceptSessionId: null, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, now, cancellationToken);
        await memberRepository.RemoveTrustedDevicesAsync(member.Id, cancellationToken);
        await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);
        await memberRepository.SaveChangesAsync(cancellationToken);
        await loginGuard.ClearAsync(member.Id, cancellationToken);

        return ResetPasswordOutcome.Success;
    }
}
