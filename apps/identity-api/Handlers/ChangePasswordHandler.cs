using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class ChangePasswordHandler(IMemberRepository memberRepository, IConnectedAppRepository connectedApps, IPasswordHasher<Member> passwordHasher, SessionStore sessionStore, TimeProvider timeProvider, PasswordReentryGuard passwordGuard) : IChangePasswordHandler
{
    public async Task<ChangePasswordResult> HandleAsync(Guid memberId, Guid currentSessionId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return new ChangePasswordResult(ChangePasswordOutcome.InvalidCurrentPassword, null);
        }

        member.PasswordHash = passwordHasher.HashPassword(member, request.NewPassword);

        // ADR-0002：刷新安全戳記使其他裝置的歷史 Session 立即失效；
        // 當前裝置由 Controller 在回應中以新戳記重新發行 Session Cookie，維持登入狀態。
        member.SecurityStamp = Guid.NewGuid().ToString("N");

        // ADR-0012：撤銷其他 Session，目前這台沿用原 Session；與上面的密碼、戳記變更同一次 SaveChanges 提交。
        await sessionStore.StageRevokeForMemberAsync(member.Id, currentSessionId, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, timeProvider.GetUtcNow(), cancellationToken);
        await memberRepository.RemoveTrustedDevicesAsync(member.Id, cancellationToken);
        await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);
        await memberRepository.SaveChangesAsync(cancellationToken);

        return new ChangePasswordResult(ChangePasswordOutcome.Success, member);
    }
}
