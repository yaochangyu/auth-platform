using MemberApi.Contracts;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.AspNetCore.Identity;

namespace MemberApi.Handlers;

public class LoginHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    TimeProvider timeProvider,
    LoginAttemptRecorder loginAttemptRecorder)
{
    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var member = request.Email.Contains('@')
            ? await memberRepository.FindByEmailAsync(request.Email, cancellationToken)
            : await memberRepository.FindByPhoneAsync(request.Email, cancellationToken);

        if (member is null)
        {
            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        var now = timeProvider.GetUtcNow();

        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken);
            return new LoginResult(LoginOutcome.AccountLocked, null, member, member.FailedLoginAttempts, member.LockoutEndAt);
        }

        var passwordVerified = passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.Password) != PasswordVerificationResult.Failed;
        if (!passwordVerified)
        {
            var lockout = (await memberRepository.RegisterFailedLoginAsync(member.Id, now, cancellationToken))!;
            member.ApplyLockout(lockout);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.InvalidPassword, null, cancellationToken);

            if (LoginLockoutPolicy.IsLocked(lockout, now))
            {
                return new LoginResult(LoginOutcome.AccountLocked, null, member, lockout.FailedLoginAttempts, lockout.LockoutEndAt);
            }

            return new LoginResult(LoginOutcome.InvalidCredentials, null, null);
        }

        // 密碼正確：重設失敗計數與鎖定狀態
        member.ApplyLockout(LoginLockoutPolicy.Cleared);

        if (member.Status == MemberStatus.Pending)
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberNotActive, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberPending, null, member);
        }

        if (member.Status == MemberStatus.Suspended)
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberSuspended, null, cancellationToken);
            return new LoginResult(LoginOutcome.MemberSuspended, null, member);
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, request.ReturnUrl);
        return new LoginResult(LoginOutcome.Success, response, member);
    }
}
