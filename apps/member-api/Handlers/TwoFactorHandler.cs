using MemberApi.Contracts;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using MemberApi.Repositories;
using MemberApi.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Handlers;

public enum TwoFactorOutcome
{
    Success,
    InvalidPassword,
    MemberNotActive,
    AlreadyEnabled,
    NotEnabled,
    SetupNotStarted,
    InvalidCode,
    Locked,
}

public record TwoFactorResult<T>(TwoFactorOutcome Outcome, T? Value = default, LoginLockoutState? Lockout = null);

// ADR-0012：Authenticator（TOTP）與復原碼。密鑰以 Data Protection 加密，復原碼只存雜湊。
public class TwoFactorHandler(
    MemberApiDbContext dbContext,
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider,
    IConfiguration configuration)
{
    public const string SecretPurpose = "MemberApi.TwoFactor.TotpSecret.v1";
    public const string EnabledSubject = "已啟用二階段驗證";
    public const string DisabledSubject = "已關閉二階段驗證";
    public const string RecoveryRegeneratedSubject = "已重新產生復原碼";

    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);
    private const int MaxFailedEnableAttempts = 5;

    private IDataProtector Protector => dataProtectionProvider.CreateProtector(SecretPurpose);

    public Task<bool> IsEnabledAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken);

    // 登入第二步使用：驗證並消耗一個第二因子（TOTP 區間或復原碼），不處理失敗計數。
    public async Task<bool?> ConsumeForLoginAsync(Guid memberId, string? code, string? recoveryCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var credential = await dbContext.TwoFactorCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken);
        return credential is null ? null : await this.ConsumeSecondFactorAsync(memberId, credential, code, recoveryCode, now, cancellationToken);
    }

    public async Task<TwoFactorStatusResponse> StatusAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var enabled = await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken);
        var remaining = enabled
            ? await dbContext.RecoveryCodes.CountAsync(c => c.MemberId == memberId && c.UsedAt == null, cancellationToken)
            : 0;
        return new TwoFactorStatusResponse(enabled, enabled, remaining);
    }

    public async Task<TwoFactorResult<TotpSetupResponse>> SetupAsync(Guid memberId, string password, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null || passwordHasher.VerifyHashedPassword(member, member.PasswordHash, password) == PasswordVerificationResult.Failed)
        {
            return new(TwoFactorOutcome.InvalidPassword);
        }

        if (member.Status != MemberStatus.Active)
        {
            return new(TwoFactorOutcome.MemberNotActive);
        }

        var credential = await dbContext.TwoFactorCredentials.SingleOrDefaultAsync(c => c.MemberId == memberId, cancellationToken);
        if (credential?.EnabledAt is not null)
        {
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        var secret = Totp.GenerateSecret();
        var now = timeProvider.GetUtcNow();
        if (credential is null)
        {
            dbContext.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = memberId, ProtectedSecret = this.Protector.Protect(secret), CreatedAt = now });
        }
        else
        {
            // 取代尚未啟用的舊密鑰，並重新起算效期與嘗試次數。
            credential.ProtectedSecret = this.Protector.Protect(secret);
            credential.CreatedAt = now;
            credential.FailedEnableAttempts = 0;
            credential.LastUsedTimeStep = 0;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var issuer = configuration["Auth:TotpIssuer"] ?? "1111 Auth Platform";
        return new(TwoFactorOutcome.Success, new TotpSetupResponse(secret, Totp.OtpAuthUri(issuer, member.Email, secret)));
    }

    public async Task<TwoFactorResult<RecoveryCodesResponse>> EnableAsync(Guid memberId, string code, CancellationToken cancellationToken)
    {
        var credential = await dbContext.TwoFactorCredentials.SingleOrDefaultAsync(c => c.MemberId == memberId, cancellationToken);
        if (credential?.EnabledAt is not null)
        {
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        var now = timeProvider.GetUtcNow();
        if (credential is null || now - credential.CreatedAt > PendingLifetime || credential.FailedEnableAttempts >= MaxFailedEnableAttempts)
        {
            return new(TwoFactorOutcome.SetupNotStarted);
        }

        var step = Totp.Validate(this.Protector.Unprotect(credential.ProtectedSecret), code, now, credential.LastUsedTimeStep);
        if (step is null)
        {
            // 只作廢待啟用的密鑰，不計入帳號鎖定（避免有 Session 的人故意鎖住會員）。
            credential.FailedEnableAttempts++;
            await dbContext.SaveChangesAsync(cancellationToken);
            return new(TwoFactorOutcome.InvalidCode);
        }

        var member = (await memberRepository.FindByIdAsync(memberId, cancellationToken))!;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 條件式更新：並行的兩個啟用請求只有一個會成功，避免產生兩批復原碼。
        var updated = await dbContext.TwoFactorCredentials
            .Where(c => c.MemberId == memberId && c.EnabledAt == null && c.LastUsedTimeStep < step)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.EnabledAt, now).SetProperty(c => c.LastUsedTimeStep, step.Value), cancellationToken);
        if (updated == 0)
        {
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        var codes = this.StageNewRecoveryCodes(memberId, now);
        this.StageNotification(member, EnabledSubject, "您的帳號已啟用二階段驗證（Authenticator）。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(TwoFactorOutcome.Success, new RecoveryCodesResponse(codes));
    }

    public async Task<TwoFactorResult<RecoveryCodesResponse>> RegenerateRecoveryCodesAsync(Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var (outcome, member, lockout) = await this.VerifySecondFactorAsync(memberId, request, cancellationToken);
        if (outcome != TwoFactorOutcome.Success)
        {
            return new(outcome, Lockout: lockout);
        }

        var now = timeProvider.GetUtcNow();
        dbContext.RecoveryCodes.RemoveRange(await dbContext.RecoveryCodes.Where(c => c.MemberId == memberId).ToListAsync(cancellationToken));
        var codes = this.StageNewRecoveryCodes(memberId, now);
        this.StageNotification(member!, RecoveryRegeneratedSubject, "您的二階段驗證復原碼已重新產生，舊的復原碼全部失效。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        member!.ApplyLockout(LoginLockoutPolicy.Cleared);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new(TwoFactorOutcome.Success, new RecoveryCodesResponse(codes));
    }

    public async Task<TwoFactorResult<object>> DisableAsync(Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var (outcome, member, lockout) = await this.VerifySecondFactorAsync(memberId, request, cancellationToken);
        if (outcome != TwoFactorOutcome.Success)
        {
            return new(outcome, Lockout: lockout);
        }

        var now = timeProvider.GetUtcNow();
        dbContext.RecoveryCodes.RemoveRange(await dbContext.RecoveryCodes.Where(c => c.MemberId == memberId).ToListAsync(cancellationToken));
        dbContext.TwoFactorCredentials.Remove(await dbContext.TwoFactorCredentials.SingleAsync(c => c.MemberId == memberId, cancellationToken));
        // 關閉後之前發出的登入票證一併作廢，之後重新啟用也不會復活。
        await memberRepository.InvalidateAsync(memberId, VerificationTokenPurpose.TwoFactorChallenge, now, cancellationToken);
        this.StageNotification(member!, DisabledSubject, "您的帳號已關閉二階段驗證。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        member!.ApplyLockout(LoginLockoutPolicy.Cleared);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new(TwoFactorOutcome.Success);
    }

    // 順序：鎖定 → 密碼 → 已啟用 → 第二因子。第二因子錯誤與密碼登入失敗共用同一組計數與鎖定政策。
    private async Task<(TwoFactorOutcome Outcome, Member? Member, LoginLockoutState? Lockout)> VerifySecondFactorAsync(
        Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return (TwoFactorOutcome.InvalidPassword, null, null);
        }

        var now = timeProvider.GetUtcNow();
        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            return (TwoFactorOutcome.Locked, member, member.Lockout);
        }

        if (passwordHasher.VerifyHashedPassword(member, member.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            return (TwoFactorOutcome.InvalidPassword, member, null);
        }

        var credential = await dbContext.TwoFactorCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken);
        if (credential is null)
        {
            return (TwoFactorOutcome.NotEnabled, member, null);
        }

        if (await this.ConsumeSecondFactorAsync(memberId, credential, request.Code, request.RecoveryCode, now, cancellationToken))
        {
            return (TwoFactorOutcome.Success, member, null);
        }

        var lockout = (await memberRepository.RegisterFailedLoginAsync(memberId, now, cancellationToken))!;
        member.ApplyLockout(lockout);
        return LoginLockoutPolicy.IsLocked(lockout, now)
            ? (TwoFactorOutcome.Locked, member, lockout)
            : (TwoFactorOutcome.InvalidCode, member, null);
    }

    private async Task<bool> ConsumeSecondFactorAsync(Guid memberId, TwoFactorCredential credential, string? code, string? recoveryCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(code))
        {
            var step = Totp.Validate(this.Protector.Unprotect(credential.ProtectedSecret), code, now, credential.LastUsedTimeStep);
            if (step is null)
            {
                return false;
            }

            // 條件式更新：並行時同一個區間的碼只有一個請求能成功。
            return await dbContext.TwoFactorCredentials
                .Where(c => c.MemberId == memberId && c.LastUsedTimeStep < step)
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.LastUsedTimeStep, step.Value), cancellationToken) == 1;
        }

        var hash = RecoveryCodeGenerator.Hash(memberId, recoveryCode!);
        return await dbContext.RecoveryCodes
            .Where(c => c.MemberId == memberId && c.CodeHash == hash && c.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.UsedAt, now), cancellationToken) == 1;
    }

    private List<string> StageNewRecoveryCodes(Guid memberId, DateTimeOffset now)
    {
        var codes = Enumerable.Range(0, RecoveryCodeGenerator.Count).Select(_ => RecoveryCodeGenerator.Generate()).ToList();
        foreach (var code in codes)
        {
            dbContext.RecoveryCodes.Add(new RecoveryCode { Id = Guid.NewGuid(), MemberId = memberId, CodeHash = RecoveryCodeGenerator.Hash(memberId, code), CreatedAt = now });
        }

        return codes;
    }

    private void StageNotification(Member member, string subject, string body, DateTimeOffset now) =>
        memberRepository.AddOutboxMessage(new OutboxMessage { Id = Guid.NewGuid(), ToEmail = member.Email, Subject = subject, Body = body, CreatedAt = now });
}
