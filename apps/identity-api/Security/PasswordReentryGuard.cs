using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

public class AccountLockedException(LoginLockoutState lockout) : Exception("帳號已因連續驗證失敗遭暫時鎖定")
{
    public LoginLockoutState Lockout { get; } = lockout;
}

// 社群登入建立的會員沒有密碼：需要「目前密碼」的操作一律要求先設定密碼（400），不計入失敗次數、不鎖定。
public class PasswordNotSetException() : Exception("會員尚未設定密碼，請先設定密碼");

// 已登入會員的「重新輸入密碼」：與登入共用同一組失敗計數與鎖定政策，避免握有 Session 的人無限次猜密碼。
// 鎖定中丟 AccountLockedException（由全域 Filter 轉成 423），不比對密碼；密碼錯誤累計失敗，第 5 次起即鎖定。
public class PasswordReentryGuard(IMemberRepository memberRepository, IPasswordHasher<Member> passwordHasher, TimeProvider timeProvider, IdentityApiDbContext dbContext, LoginAttemptRecorder loginAttemptRecorder)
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

        var now = timeProvider.GetUtcNow();

        // 鎖定判斷、比對密碼、失敗計數在同一個列鎖內完成，並行請求不可能超過鎖定門檻的猜測次數。
        var attempt = await memberRepository.AttemptPasswordAsync(
            member.Id,
            () => member.PasswordHash is { Length: > 0 } hash && passwordHasher.VerifyHashedPassword(member, hash, password) != PasswordVerificationResult.Failed,
            now,
            cancellationToken);
        member.ApplyLockout(attempt.Lockout);

        // 失敗（含鎖定中被拒）寫入登入紀錄，登入方式為 reentry，會員才看得出是哪個操作在猜密碼、為何被鎖。
        if (attempt.Outcome == PasswordAttemptOutcome.Locked)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken, ReentryMethod);
        }
        else if (attempt.Outcome == PasswordAttemptOutcome.Failed)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.InvalidPassword, null, cancellationToken, ReentryMethod);
        }

        if (attempt.Outcome == PasswordAttemptOutcome.Locked || (attempt.Outcome == PasswordAttemptOutcome.Failed && LoginLockoutPolicy.IsLocked(attempt.Lockout, now)))
        {
            throw new AccountLockedException(attempt.Lockout);
        }

        if (attempt.Outcome == PasswordAttemptOutcome.Verified)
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

        return false;
    }
}
