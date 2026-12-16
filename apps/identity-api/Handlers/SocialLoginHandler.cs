using System.ComponentModel.DataAnnotations;
using System.Text;
using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum SocialLoginOutcome
{
    SignedIn,
    LinkRequired,
    AccountLocked,
    TwoFactorRequired,
    MemberSuspended,
    Failed,
}

public sealed record SocialLoginResult(SocialLoginOutcome Outcome, Member? Member = null, TwoFactorChallengeResponse? Challenge = null);

// 提供者回傳的資料一律視為不可信輸入：email 驗證格式與長度，名稱截斷到顯示名稱上限。
public sealed record SocialProfile(string Provider, string Subject, string? Email, bool EmailVerified, string? Name);

public class SocialLoginHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider, LoginAttemptRecorder loginAttemptRecorder, LoginChallengeIssuer challengeIssuer)
{
    private const int DisplayNameMaxLength = 50;
    private const int EmailMaxLength = 254;
    private static readonly EmailAddressAttribute EmailAttribute = new();

    public async Task<SocialLoginResult> HandleAsync(SocialProfile profile, string? returnUrl, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        var existing = await this.FindMemberAsync(profile, cancellationToken);
        if (existing is not null)
        {
            return await this.SignInExistingAsync(profile, existing, returnUrl, trustedDeviceToken, cancellationToken);
        }

        var email = profile.Email?.Trim();
        if (string.IsNullOrEmpty(email) || email.Length > EmailMaxLength || !EmailAttribute.IsValid(email))
        {
            return new SocialLoginResult(SocialLoginOutcome.Failed);
        }

        if (await dbContext.Members.AnyAsync(member => member.Email == email, cancellationToken))
        {
            // 同 email 的會員可能正是並行的另一個請求剛為「同一個社群帳號」建立的：再查一次身分，找得到就直接登入。
            var raced = await this.FindMemberAsync(profile, cancellationToken);
            return raced is null ? new SocialLoginResult(SocialLoginOutcome.LinkRequired) : await this.SignInExistingAsync(profile, raced, returnUrl, trustedDeviceToken, cancellationToken);
        }

        var now = timeProvider.GetUtcNow();
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = DisplayNameFor(profile.Name, email),
            Status = MemberStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = profile.EmailVerified ? now : null,
            CreatedAt = now,
        };
        dbContext.Members.Add(member);
        dbContext.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            Provider = profile.Provider,
            Subject = profile.Subject,
            LinkedAt = now,
            LastLoginAt = now,
        });

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // 同一個社群帳號的並行首次登入：另一個請求先建立了會員與身分；放棄自己的寫入，改以對方建立的會員登入。
            dbContext.ChangeTracker.Clear();
            var winner = await this.FindMemberAsync(profile, cancellationToken);
            return winner is null ? new SocialLoginResult(SocialLoginOutcome.Failed) : await this.SignInExistingAsync(profile, winner, returnUrl, trustedDeviceToken, cancellationToken);
        }

        return new SocialLoginResult(SocialLoginOutcome.SignedIn, member);
    }

    private Task<Member?> FindMemberAsync(SocialProfile profile, CancellationToken cancellationToken) =>
        dbContext.ExternalIdentities
            .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject)
            .Join(dbContext.Members, identity => identity.MemberId, member => member.Id, (_, member) => member)
            .SingleOrDefaultAsync(cancellationToken);

    // 與密碼登入同一組規則：鎖定中、停權、未啟用都拒絕並留下失敗紀錄（登入方式為提供者）；通過才更新最後登入時間。
    private async Task<SocialLoginResult> SignInExistingAsync(SocialProfile profile, Member member, string? returnUrl, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (LoginLockoutPolicy.IsLocked(member.Lockout, now))
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.AccountLocked, null, cancellationToken, profile.Provider);
            return new SocialLoginResult(SocialLoginOutcome.AccountLocked, member);
        }

        if (member.Status == MemberStatus.Suspended)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberSuspended, null, cancellationToken, profile.Provider);
            return new SocialLoginResult(SocialLoginOutcome.MemberSuspended, member);
        }

        if (member.Status != MemberStatus.Active)
        {
            await loginAttemptRecorder.RecordAsync(member.Id, LoginFailureReasons.MemberNotActive, null, cancellationToken, profile.Provider);
            return new SocialLoginResult(SocialLoginOutcome.Failed, member);
        }

        await dbContext.ExternalIdentities
            .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject)
            .ExecuteUpdateAsync(setters => setters.SetProperty(identity => identity.LastLoginAt, now), cancellationToken);

        // 社群帳號驗證的是「你是誰」，不能取代會員自己開啟的第二因子：未通過第二步前不建立 Session，
        // 改發與密碼登入相同的待驗證票證，由前端走既有的 POST /auth/login/two-factor 完成。
        var secondFactor = await challengeIssuer.EvaluateAsync(member, trustedDeviceToken, cancellationToken);
        if (secondFactor.Required)
        {
            var challenge = await challengeIssuer.IssueAsync(member, returnUrl, secondFactor, cancellationToken);
            return new SocialLoginResult(SocialLoginOutcome.TwoFactorRequired, member, challenge);
        }

        // 與密碼登入一致：不須第二步的成功登入清除失敗計數；須第二步時留待第二步成功後再清。
        if (member.FailedLoginAttempts > 0 || member.LockoutEndAt is not null)
        {
            member.ApplyLockout(LoginLockoutPolicy.Cleared);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return new SocialLoginResult(SocialLoginOutcome.SignedIn, member);
    }

    private static string DisplayNameFor(string? name, string email)
    {
        var source = string.IsNullOrWhiteSpace(name) ? email[..email.IndexOf('@')] : name.Trim();
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in source.EnumerateRunes())
        {
            if (count++ == DisplayNameMaxLength)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }
}
