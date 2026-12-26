using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum TwoFactorOutcome
{
    Success,
    InvalidPassword,
    MemberNotActive,
    AlreadyEnabled,
    NotEnabled,
    SetupNotStarted,
    InvalidCode,
    RateLimited,
    Mandatory,
}

public enum SecondFactorTarget
{
    Any,
    Totp,
    EmailOtp,
}

public record TwoFactorResult<T>(TwoFactorOutcome Outcome, T? Value = default);

// ADR-0012：Authenticator（TOTP）與復原碼。密鑰以 Data Protection 加密，復原碼只存雜湊。
public class TwoFactorHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider,
    IConfiguration configuration,
    EmailOtpHandler emailOtpHandler,
    PasswordReentryGuard passwordGuard,
    LoginGuard loginGuard)
{
    public const string SecretPurpose = "IdentityApi.TwoFactor.TotpSecret.v1";
    public const string EnabledSubject = "已啟用二階段驗證";
    public const string DisabledSubject = "已關閉二階段驗證";
    public const string RecoveryRegeneratedSubject = "已重新產生復原碼";
    public const string EmailOtpEnabledSubject = "已啟用 Email 二階段驗證";
    public const string EmailOtpDisabledSubject = "已關閉 Email 二階段驗證";
    public const string TotpDisabledSubject = "已關閉 Authenticator 二階段驗證";

    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);
    private const int MaxFailedEnableAttempts = 5;

    private IDataProtector Protector => dataProtectionProvider.CreateProtector(SecretPurpose);

    public async Task<bool> IsEnabledAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var (totp, emailOtp) = await this.EnabledMethodsAsync(memberId, cancellationToken);
        return totp || emailOtp;
    }

    public async Task<(bool Totp, bool EmailOtp)> EnabledMethodsAsync(Guid memberId, CancellationToken cancellationToken) => (
        await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken),
        await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == memberId, cancellationToken));

    // 登入第二步使用：驗證並消耗一個第二因子；null 代表這位會員沒有任何已啟用的第二因子。
    public async Task<bool?> ConsumeForLoginAsync(Guid memberId, string? code, string? recoveryCode, string? emailCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (totp, emailOtp) = await this.EnabledMethodsAsync(memberId, cancellationToken);
        return totp || emailOtp ? await this.ConsumeSecondFactorAsync(memberId, totp, emailOtp, code, recoveryCode, emailCode, now, cancellationToken) : null;
    }

    public async Task<TwoFactorStatusResponse> StatusAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var (totp, emailOtp) = await this.EnabledMethodsAsync(memberId, cancellationToken);
        var enabled = totp || emailOtp;
        var remaining = enabled
            ? await dbContext.RecoveryCodes.CountAsync(c => c.MemberId == memberId && c.UsedAt == null, cancellationToken)
            : 0;
        return new TwoFactorStatusResponse(enabled, totp, emailOtp, emailOtp && !totp, remaining);
    }

    public async Task<TwoFactorResult<TotpSetupResponse>> SetupAsync(Guid memberId, string password, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(member, password, cancellationToken))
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
            // 只作廢待啟用的密鑰，不計入退避（驗證碼錯誤只作廢待啟用的設定，不累計失敗次數）。
            credential.FailedEnableAttempts++;
            await dbContext.SaveChangesAsync(cancellationToken);
            return new(TwoFactorOutcome.InvalidCode);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for no key update", cancellationToken);
        var member = (await memberRepository.FindByIdAsync(memberId, cancellationToken))!;
        await dbContext.Entry(member).ReloadAsync(cancellationToken);

        // 條件式更新：並行的兩個啟用請求只有一個會成功，避免產生兩批復原碼。
        var updated = await dbContext.TwoFactorCredentials
            .Where(c => c.MemberId == memberId && c.EnabledAt == null && c.LastUsedTimeStep < step)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.EnabledAt, now).SetProperty(c => c.LastUsedTimeStep, step.Value), cancellationToken);
        if (updated == 0)
        {
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        // 復原碼屬於整個 2FA：已有其他第二因子（已有復原碼）時不再發新的。
        var codes = await this.StageRecoveryCodesIfFirstFactorAsync(memberId, otherFactorEnabled: await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == memberId, cancellationToken), now, cancellationToken);
        // 啟用 2FA 前申請、尚未確認的 Email 變更權杖作廢，避免繞過變更 Email 的第二因子。
        await memberRepository.InvalidateAsync(memberId, VerificationTokenPurpose.EmailChange, now, cancellationToken);
        this.StageNotification(member, EnabledSubject, "您的帳號已啟用二階段驗證（Authenticator）。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(TwoFactorOutcome.Success, new RecoveryCodesResponse(codes));
    }

    public async Task<TwoFactorResult<int?>> SendEmailOtpAsync(Guid memberId, string password, string purpose, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return new(TwoFactorOutcome.InvalidPassword);
        }

        if (!await passwordGuard.VerifyAsync(member, password, cancellationToken))
        {
            return new(TwoFactorOutcome.InvalidPassword);
        }

        var emailOtpEnabled = await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == memberId, cancellationToken);
        if (purpose == "enable")
        {
            if (member.Status != MemberStatus.Active)
            {
                return new(TwoFactorOutcome.MemberNotActive);
            }

            if (emailOtpEnabled)
            {
                return new(TwoFactorOutcome.AlreadyEnabled);
            }
        }
        else if (!emailOtpEnabled)
        {
            return new(TwoFactorOutcome.NotEnabled);
        }

        var retryAfter = await emailOtpHandler.SendAsync(member, cancellationToken);
        return retryAfter is null ? new(TwoFactorOutcome.Success) : new(TwoFactorOutcome.RateLimited, retryAfter);
    }

    public async Task<TwoFactorResult<RecoveryCodesResponse>> EnableEmailOtpAsync(Guid memberId, string code, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // 鎖住會員列再核銷驗證碼，避免與確認 Email 變更並行時產生循環等待或漏作廢變更權杖。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for no key update", cancellationToken);

        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return new(TwoFactorOutcome.MemberNotActive);
        }

        await dbContext.Entry(member).ReloadAsync(cancellationToken);
        if (member.Status != MemberStatus.Active)
        {
            return new(TwoFactorOutcome.MemberNotActive);
        }

        if (await dbContext.EmailOtpFactors.AnyAsync(f => f.MemberId == memberId, cancellationToken))
        {
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        if (!await emailOtpHandler.TryConsumeAsync(memberId, code, now, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            // 只作廢該碼，不計入退避（驗證碼錯誤只作廢待啟用的設定，不累計失敗次數）。
            await emailOtpHandler.RegisterFailedAttemptAsync(memberId, now, cancellationToken);
            return new(TwoFactorOutcome.InvalidCode);
        }

        dbContext.EmailOtpFactors.Add(new EmailOtpFactor { MemberId = memberId, EnabledAt = now });
        var codes = await this.StageRecoveryCodesIfFirstFactorAsync(memberId, otherFactorEnabled: await dbContext.TwoFactorCredentials.AnyAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken), now, cancellationToken);
        await memberRepository.InvalidateAsync(memberId, VerificationTokenPurpose.EmailChange, now, cancellationToken);
        this.StageNotification(member, EmailOtpEnabledSubject, "您的帳號已啟用二階段驗證（Email 驗證碼）。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 並行的另一個綁定請求先完成了。
            return new(TwoFactorOutcome.AlreadyEnabled);
        }

        await transaction.CommitAsync(cancellationToken);
        return new(TwoFactorOutcome.Success, new RecoveryCodesResponse(codes));
    }

    public async Task<TwoFactorResult<RecoveryCodesResponse>> RegenerateRecoveryCodesAsync(Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var (outcome, member) = await this.VerifySecondFactorAsync(memberId, request, SecondFactorTarget.Any, cancellationToken);
        if (outcome != TwoFactorOutcome.Success)
        {
            return new(outcome);
        }

        var now = timeProvider.GetUtcNow();
        dbContext.RecoveryCodes.RemoveRange(await dbContext.RecoveryCodes.Where(c => c.MemberId == memberId).ToListAsync(cancellationToken));
        var codes = this.StageNewRecoveryCodes(memberId, now);
        this.StageNotification(member!, RecoveryRegeneratedSubject, "您的二階段驗證復原碼已重新產生，舊的復原碼全部失效。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new(TwoFactorOutcome.Success, new RecoveryCodesResponse(codes));
    }

    // 解除 Authenticator；Email 驗證碼仍綁定時復原碼保留，否則 2FA 完全關閉。
    public Task<TwoFactorResult<object>> DisableAsync(Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken) =>
        this.DisableFactorAsync(memberId, request, SecondFactorTarget.Totp, cancellationToken);

    public Task<TwoFactorResult<object>> DisableEmailOtpAsync(Guid memberId, SecondFactorRequest request, CancellationToken cancellationToken) =>
        this.DisableFactorAsync(memberId, request, SecondFactorTarget.EmailOtp, cancellationToken);

    private async Task<TwoFactorResult<object>> DisableFactorAsync(Guid memberId, SecondFactorRequest request, SecondFactorTarget target, CancellationToken cancellationToken)
    {
        var (outcome, member) = await this.VerifySecondFactorAsync(memberId, request, target, cancellationToken, rejectLastForSuperAdmin: true);
        if (outcome != TwoFactorOutcome.Success)
        {
            return new(outcome);
        }

        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 鎖定會員列後才判斷（#123）：兩種因子並行各解除一種時，後到的請求要看到前一個的結果。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {memberId} for no key update", cancellationToken);
        var (totp, emailOtp) = await this.EnabledMethodsAsync(memberId, cancellationToken);
        if (!(target == SecondFactorTarget.Totp ? totp : emailOtp))
        {
            return new(TwoFactorOutcome.NotEnabled);
        }

        var otherRemains = target == SecondFactorTarget.Totp ? emailOtp : totp;
        if (!otherRemains && await dbContext.Members.AnyAsync(m => m.Id == memberId && m.Role == MemberRoles.SuperAdmin, cancellationToken))
        {
            return new(TwoFactorOutcome.Mandatory);
        }

        if (target == SecondFactorTarget.Totp)
        {
            dbContext.TwoFactorCredentials.Remove(await dbContext.TwoFactorCredentials.SingleAsync(c => c.MemberId == memberId, cancellationToken));
        }
        else
        {
            dbContext.EmailOtpFactors.Remove(await dbContext.EmailOtpFactors.SingleAsync(f => f.MemberId == memberId, cancellationToken));
            var pendingCode = await dbContext.EmailOtps.SingleOrDefaultAsync(otp => otp.MemberId == memberId, cancellationToken);
            if (pendingCode is not null)
            {
                dbContext.EmailOtps.Remove(pendingCode);
            }
        }

        string subject;
        if (otherRemains)
        {
            subject = target == SecondFactorTarget.Totp ? TotpDisabledSubject : EmailOtpDisabledSubject;
        }
        else
        {
            // 最後一種第二因子解除：復原碼一併刪除，之前發出的登入票證也作廢，之後重新啟用不會復活。
            dbContext.RecoveryCodes.RemoveRange(await dbContext.RecoveryCodes.Where(c => c.MemberId == memberId).ToListAsync(cancellationToken));
            await memberRepository.InvalidateAsync(memberId, VerificationTokenPurpose.TwoFactorChallenge, now, cancellationToken);
            await memberRepository.RemoveTrustedDevicesAsync(memberId, cancellationToken);
            subject = DisabledSubject;
        }

        this.StageNotification(member!, subject, "您的帳號已關閉" + (otherRemains ? (target == SecondFactorTarget.Totp ? " Authenticator " : " Email 驗證碼 ") : string.Empty) + "二階段驗證。若不是您本人操作，請立即變更密碼並聯絡客服。", now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(TwoFactorOutcome.Success);
    }

    // 順序：停用／等待 → 密碼 → 目標因子已啟用 →（解除時先擋超級管理員最後一個因子，避免消耗第二因子）→ 第二因子。第二因子錯誤與密碼登入失敗共用同一組退避與帳號累計。
    public async Task<(TwoFactorOutcome Outcome, Member? Member)> VerifySecondFactorAsync(
        Guid memberId, SecondFactorRequest request, SecondFactorTarget target, CancellationToken cancellationToken, bool rejectLastForSuperAdmin = false)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return (TwoFactorOutcome.InvalidPassword, null);
        }

        if (!await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return (TwoFactorOutcome.InvalidPassword, member);
        }

        var (totp, emailOtp) = await this.EnabledMethodsAsync(memberId, cancellationToken);
        var targetEnabled = target switch
        {
            SecondFactorTarget.Totp => totp,
            SecondFactorTarget.EmailOtp => emailOtp,
            _ => totp || emailOtp,
        };
        if (!targetEnabled)
        {
            return (TwoFactorOutcome.NotEnabled, member);
        }

        if (rejectLastForSuperAdmin && member.Role == MemberRoles.SuperAdmin && !(target == SecondFactorTarget.Totp ? emailOtp : totp))
        {
            return (TwoFactorOutcome.Mandatory, member);
        }

        var now = timeProvider.GetUtcNow();
        var verified = await loginGuard.SecondFactorAsync(
            memberId,
            null,
            null,
            () => this.ConsumeSecondFactorAsync(memberId, totp, emailOtp, request.Code, request.RecoveryCode, request.EmailCode, now, cancellationToken),
            cancellationToken);
        return (verified == true ? TwoFactorOutcome.Success : TwoFactorOutcome.InvalidCode, member);
    }

    // 只接受已啟用的因子：沒啟用的因子送來的碼一律視為錯誤。
    private async Task<bool> ConsumeSecondFactorAsync(Guid memberId, bool totpEnabled, bool emailOtpEnabled, string? code, string? recoveryCode, string? emailCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(code))
        {
            var credential = totpEnabled
                ? await dbContext.TwoFactorCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.MemberId == memberId && c.EnabledAt != null, cancellationToken)
                : null;
            if (credential is null)
            {
                return false;
            }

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

        if (!string.IsNullOrEmpty(emailCode))
        {
            if (!emailOtpEnabled)
            {
                return false;
            }

            if (await emailOtpHandler.TryConsumeAsync(memberId, emailCode, now, cancellationToken))
            {
                return true;
            }

            await emailOtpHandler.RegisterFailedAttemptAsync(memberId, now, cancellationToken);
            return false;
        }

        var hash = RecoveryCodeGenerator.Hash(memberId, recoveryCode!);
        return await dbContext.RecoveryCodes
            .Where(c => c.MemberId == memberId && c.CodeHash == hash && c.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.UsedAt, now), cancellationToken) == 1;
    }

    // 復原碼屬於整個 2FA：另一種第二因子已啟用時沿用既有復原碼（回空），否則清掉殘留並發新的 10 組。
    private async Task<List<string>> StageRecoveryCodesIfFirstFactorAsync(Guid memberId, bool otherFactorEnabled, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (otherFactorEnabled)
        {
            return [];
        }

        dbContext.RecoveryCodes.RemoveRange(await dbContext.RecoveryCodes.Where(c => c.MemberId == memberId).ToListAsync(cancellationToken));
        return this.StageNewRecoveryCodes(memberId, now);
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
        memberRepository.AddOutboxMessage(new OutboxMessage { Id = Guid.NewGuid(), ToEmail = member.Email, Subject = subject, Body = body, CreatedAt = now, MaxRetries = OutboxMessage.NotificationMaxRetries });
}
