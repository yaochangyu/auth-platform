using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using MemberApi.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Security;

public class AccountLockedException(LoginLockoutState lockout) : Exception("帳號已因連續驗證失敗遭暫時鎖定")
{
    public LoginLockoutState Lockout { get; } = lockout;
}

// 已登入會員的「重新輸入密碼」：與登入共用同一組失敗計數與鎖定政策，避免握有 Session 的人無限次猜密碼。
// 鎖定中丟 AccountLockedException（由全域 Filter 轉成 423），不比對密碼；密碼錯誤累計失敗，第 5 次起即鎖定。
public class PasswordReentryGuard(IMemberRepository memberRepository, IPasswordHasher<Member> passwordHasher, TimeProvider timeProvider, MemberApiDbContext dbContext)
{
    public async Task<bool> VerifyAsync([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Member? member, string password, CancellationToken cancellationToken)
    {
        if (member is null)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            throw new AccountLockedException(member.Lockout);
        }

        if (passwordHasher.VerifyHashedPassword(member, member.PasswordHash, password) != PasswordVerificationResult.Failed)
        {
            // 與登入一致：沒有啟用 2FA 時密碼正確即歸零；已啟用 2FA 則不歸零（否則可用正確密碼反覆重置，無限猜第二因子）。
            if (member.FailedLoginAttempts > 0
                && !await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == member.Id && c.EnabledAt != null, cancellationToken)
                && !await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == member.Id, cancellationToken))
            {
                await dbContext.Members.Where(m => m.Id == member.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.FailedLoginAttempts, 0).SetProperty(m => m.LockoutEndAt, (DateTimeOffset?)null), cancellationToken);
                member.ApplyLockout(LoginLockoutPolicy.Cleared);
            }

            return true;
        }

        var failed = await memberRepository.RegisterFailedLoginAsync(member.Id, now, cancellationToken);
        if (failed is null)
        {
            return false;
        }

        member.ApplyLockout(failed);
        if (LoginLockoutPolicy.IsLocked(failed, now))
        {
            throw new AccountLockedException(failed);
        }

        return false;
    }
}
