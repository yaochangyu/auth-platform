using MemberApi.Contracts;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Handlers;

public enum LoginTwoFactorOutcome
{
    Success,
    InvalidChallenge,
    InvalidCode,
    Locked,
}

public record LoginTwoFactorResult(LoginTwoFactorOutcome Outcome, Member? Member = null, LoginResponse? Response = null, LoginLockoutState? Lockout = null);

// ADR-0012：登入第二步。票證有效才比對第二因子；失敗計數以會員為單位，與密碼登入共用。
public class LoginTwoFactorHandler(
    MemberApiDbContext dbContext,
    IMemberRepository memberRepository,
    TwoFactorHandler twoFactorHandler,
    TimeProvider timeProvider,
    LoginAttemptRecorder loginAttemptRecorder)
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    public const string MethodName = "two-factor";
    public const string RecoveryUsedSubject = "已使用復原碼登入";

    public async Task<LoginTwoFactorResult> CompleteAsync(TwoFactorLoginRequest request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = await memberRepository.FindVerificationTokenByHashAsync(VerificationTokenHasher.Hash(request.ChallengeToken), cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.TwoFactorChallenge || token.UsedAt is not null || token.ExpiresAt <= now)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        var member = await memberRepository.FindByIdAsync(token.MemberId, cancellationToken);
        if (member is null || member.Status != MemberStatus.Active || !await twoFactorHandler.IsEnabledAsync(member.Id, cancellationToken))
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken, MethodName);
            return new(LoginTwoFactorOutcome.Locked, member, Lockout: member.Lockout);
        }

        var consumed = await twoFactorHandler.ConsumeForLoginAsync(member.Id, request.Code, request.RecoveryCode, now, cancellationToken);
        if (consumed != true)
        {
            var lockout = (await memberRepository.RegisterFailedLoginAsync(member.Id, now, cancellationToken))!;
            member.ApplyLockout(lockout);
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.InvalidSecondFactor, null, cancellationToken, MethodName);
            return LoginLockoutPolicy.IsLocked(lockout, now)
                ? new(LoginTwoFactorOutcome.Locked, member, Lockout: lockout)
                : new(LoginTwoFactorOutcome.InvalidCode, member);
        }

        // 票證只能成功使用一次：條件式更新，並行的兩個請求只有一個能完成登入。
        var ticketUsed = await dbContext.VerificationTokens
            .Where(candidate => candidate.Id == token.Id && candidate.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.UsedAt, now), cancellationToken);
        if (ticketUsed == 0)
        {
            return new(LoginTwoFactorOutcome.InvalidChallenge);
        }

        member.ApplyLockout(LoginLockoutPolicy.Cleared);
        if (!string.IsNullOrEmpty(request.RecoveryCode))
        {
            var remaining = await dbContext.RecoveryCodes.CountAsync(code => code.MemberId == member.Id && code.UsedAt == null, cancellationToken);
            memberRepository.AddOutboxMessage(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = member.Email,
                Subject = RecoveryUsedSubject,
                Body = $"您的帳號剛剛使用復原碼完成登入，剩餘 {remaining} 組復原碼。若不是您本人操作，請立即變更密碼並重新產生復原碼。",
                CreatedAt = now,
            });
        }

        await memberRepository.SaveChangesAsync(cancellationToken);

        return new(LoginTwoFactorOutcome.Success, member, new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, token.Payload));
    }
}
