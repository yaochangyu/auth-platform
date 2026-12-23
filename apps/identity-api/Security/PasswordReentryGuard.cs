using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 社群登入建立的會員沒有密碼：需要「目前密碼」的操作一律要求先設定密碼（400），不計入失敗次數、不觸發退避。
public class PasswordNotSetException() : Exception("會員尚未設定密碼，請先設定密碼");

// 已登入會員的「重新輸入密碼」：與登入共用同一組退避與帳號累計（LoginGuard），避免握有 Session 的人無限次猜密碼。
public class PasswordReentryGuard(IPasswordHasher<Member> passwordHasher, IdentityApiDbContext dbContext, LoginGuard loginGuard)
{
    public const string ReentryMethod = "reentry";

    public async Task<bool> VerifyAsync([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Member? member, string password, CancellationToken cancellationToken)
    {
        if (member is null)
        {
            return false;
        }

        if (string.IsNullOrEmpty(member.PasswordHash))
        {
            throw new PasswordNotSetException();
        }

        // 與登入一致：沒有啟用 2FA 時密碼正確即歸零；已啟用 2FA 則不歸零（否則可用正確密碼反覆重置，無限猜第二因子）。
        var hasSecondFactor = await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == member.Id && c.EnabledAt != null, cancellationToken)
            || await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == member.Id, cancellationToken);

        return await loginGuard.PasswordAsync(
            LoginSubject.Member(member.Id),
            ReentryMethod,
            () => passwordHasher.VerifyHashedPassword(member, member.PasswordHash, password) != PasswordVerificationResult.Failed,
            !hasSecondFactor,
            cancellationToken);
    }
}
