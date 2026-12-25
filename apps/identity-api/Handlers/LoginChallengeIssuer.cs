using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;

namespace IdentityApi.Handlers;

// 會員啟用的第二因子，以及這個瀏覽器是否帶有有效的信任裝置 Cookie。
public sealed record SecondFactorRequirement(bool HasTotp, bool HasEmailOtp, bool Trusted)
{
    // 已啟用任何第二因子，且不是已信任的裝置：登入第一步不可建立 Session。
    public bool Required => (this.HasTotp || this.HasEmailOtp) && !this.Trusted;
}

// 密碼登入與社群登入共用：判斷是否須通過第二因子，並簽發待驗證票證（5 分鐘、單次使用、綁定回跳目標）。
public class LoginChallengeIssuer(IMemberRepository memberRepository, TwoFactorHandler twoFactorHandler, TimeProvider timeProvider)
{
    public async Task<SecondFactorRequirement> EvaluateAsync(Member member, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        var (hasTotp, hasEmailOtp) = await twoFactorHandler.EnabledMethodsAsync(member.Id, cancellationToken);
        // 帶著有效的信任裝置 Cookie（屬於這位會員、未過期、未被清除）視同沒有啟用 2FA。
        var trusted = (hasTotp || hasEmailOtp) && !string.IsNullOrEmpty(trustedDeviceToken)
            && await memberRepository.IsTrustedDeviceAsync(member.Id, VerificationTokenHasher.Hash(trustedDeviceToken), timeProvider.GetUtcNow(), cancellationToken);
        return new SecondFactorRequirement(hasTotp, hasEmailOtp, trusted);
    }

    public async Task<TwoFactorChallengeResponse> IssueAsync(Member member, string? returnUrl, SecondFactorRequirement requirement, CancellationToken cancellationToken, bool viaSocial = false, bool passwordResetRequired = false)
    {
        var now = timeProvider.GetUtcNow();

        // 同一會員同時只有一張有效票證；票證只存雜湊，綁定會員與回跳目標（Payload）。
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.TwoFactorChallenge, now, cancellationToken);
        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.TwoFactorChallenge,
            Payload = returnUrl,
            ViaSocial = viaSocial,
            PasswordResetRequired = passwordResetRequired,
            ExpiresAt = now + LoginTwoFactorHandler.ChallengeLifetime,
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);

        string[] methods = [.. requirement.HasTotp ? new[] { "totp" } : [], .. requirement.HasEmailOtp ? new[] { "email-otp" } : [], "recovery-code"];
        return new TwoFactorChallengeResponse(true, rawToken, (int)LoginTwoFactorHandler.ChallengeLifetime.TotalSeconds, methods, requirement.HasTotp ? "totp" : "email-otp");
    }
}
