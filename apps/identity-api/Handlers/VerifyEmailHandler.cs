using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;

namespace IdentityApi.Handlers;

public class VerifyEmailHandler(IMemberRepository memberRepository, TimeProvider timeProvider)
{
    public async Task<VerifyEmailResult> VerifyAsync(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var tokenHash = VerificationTokenHasher.Hash(request.VerificationToken);
        var token = await memberRepository.FindVerificationTokenByHashAsync(tokenHash, cancellationToken);
        // A2：嚴格限制只接受 EmailVerification 或 EmployeeEmailVerification，避免拿 changeToken 等其他權杖冒充。
        if (token is null || token.Purpose is not (VerificationTokenPurpose.EmailVerification or VerificationTokenPurpose.EmployeeEmailVerification))
        {
            return new VerifyEmailResult(VerifyEmailOutcome.TokenNotFound, null);
        }

        if (token.Purpose == VerificationTokenPurpose.EmailVerification)
        {
            // 升版前寄出的一般會員註冊驗證權杖一律視為失效，避免以註冊前設定的密碼啟用。
            return new VerifyEmailResult(VerifyEmailOutcome.TokenExpiredOrUsed, null);
        }

        var now = timeProvider.GetUtcNow();
        if (token.UsedAt is not null || token.ExpiresAt < now)
        {
            return new VerifyEmailResult(VerifyEmailOutcome.TokenExpiredOrUsed, null);
        }

        var member = token.Member!;
        if (token.Purpose == VerificationTokenPurpose.EmployeeEmailVerification)
        {
            if (member.AuthSource != AuthSources.Ldap)
            {
                return new VerifyEmailResult(VerifyEmailOutcome.TokenNotFound, null);
            }

            if (member.EmailVerifiedAt is not null)
            {
                return new VerifyEmailResult(VerifyEmailOutcome.MemberNotPending, null);
            }

            token.UsedAt = now;
            member.EmailVerifiedAt = now;
            await memberRepository.SaveChangesAsync(cancellationToken);

            return new VerifyEmailResult(
                VerifyEmailOutcome.Verified,
                new VerifyEmailResponse(member.Id, member.Email, member.Status, "員工信箱驗證成功。"));
        }

        if (member.Status != MemberStatus.Pending)
        {
            return new VerifyEmailResult(VerifyEmailOutcome.MemberNotPending, null);
        }

        token.UsedAt = now;
        member.Status = MemberStatus.Active;
        member.EmailVerifiedAt = now;

        await memberRepository.SaveChangesAsync(cancellationToken);

        var response = new VerifyEmailResponse(
            member.Id,
            member.Email,
            MemberStatus.Active,
            "信箱驗證成功，會員身分已啟用，現在可登入使用。");

        return new VerifyEmailResult(VerifyEmailOutcome.Verified, response);
    }
}
