using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Handlers;

public class ChangePasswordHandler(IMemberRepository memberRepository, PasswordChanger passwordChanger, PasswordReentryGuard passwordGuard) : IChangePasswordHandler
{
    public async Task<ChangePasswordResult> HandleAsync(Guid memberId, Guid currentSessionId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null || !await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return new ChangePasswordResult(ChangePasswordOutcome.InvalidCurrentPassword, null);
        }

        // 當前裝置沿用原 Session，由 Controller 在回應中以新戳記重新發行 Cookie。
        try
        {
            await passwordChanger.ApplyAsync(
                member,
                member.AuthSource == AuthSources.Ldap ? request.CurrentPassword : null,
                request.NewPassword,
                currentSessionId,
                consume: null,
                AuditActions.PasswordChange,
                new { trigger = "voluntary", authSource = member.AuthSource },
                cancellationToken);
        }
        catch (IdentityApi.Directories.DirectoryInvalidCredentialsException)
        {
            return new ChangePasswordResult(ChangePasswordOutcome.InvalidCurrentPassword, null);
        }

        return new ChangePasswordResult(ChangePasswordOutcome.Success, member);
    }
}
