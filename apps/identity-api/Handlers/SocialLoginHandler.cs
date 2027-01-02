using System.ComponentModel.DataAnnotations;
using System.Text;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum SocialLoginOutcome
{
    SignedIn,
    LinkRequired,
    TwoFactorRequired,
    MemberSuspended,
    EmailRequired,
    Failed,
}

public sealed record SocialLoginResult(SocialLoginOutcome Outcome, Member? Member = null, TwoFactorChallengeResponse? Challenge = null);

// 提供者回傳的資料一律視為不可信輸入：email 驗證格式與長度，名稱截斷到顯示名稱上限。
public sealed record SocialProfile(string Provider, string Subject, string? Email, bool EmailVerified, string? Name, bool IsPrivateEmail = false);

public class SocialLoginHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider, LoginAttemptRecorder loginAttemptRecorder, LoginChallengeIssuer challengeIssuer, LoginGuard loginGuard)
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

        // 這個社群帳號曾被會員明確解除綁定：不自動綁回去、也不建立新會員，請先以原方式登入再到會員中心重新綁定。
        if (await dbContext.ExternalIdentities.IgnoreQueryFilters()
            .AnyAsync(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject && identity.UnlinkedAt != null, cancellationToken))
        {
            return new SocialLoginResult(SocialLoginOutcome.LinkRequired);
        }

        var email = profile.Email?.Trim();
        if (!IsUsableEmail(email))
        {
            // 提供者沒有給可用的 email：不建立會員，請對方補填 Email 並通過驗證碼（SocialSignupHandler）。
            return new SocialLoginResult(SocialLoginOutcome.EmailRequired);
        }

        // 比對不分大小寫：註冊時 Email 沒有正規化，Link@Example.com 與 link@example.com 是同一個人；
        // 若本站有多筆只差大小寫的會員，無法判斷是誰，一律不綁定。
        var lowered = email.ToLowerInvariant();
        var sameEmailMembers = await dbContext.Members.AsNoTracking().Where(member => member.Email.ToLower() == lowered).Take(2).ToListAsync(cancellationToken);
        if (sameEmailMembers.Count > 0)
        {
            var sameEmail = sameEmailMembers[0];
            // 同 email 的會員可能正是並行的另一個請求剛為「同一個社群帳號」建立的：再查一次身分，找得到就直接登入。
            var raced = await this.FindMemberAsync(profile, cancellationToken);
            if (raced is not null)
            {
                return await this.SignInExistingAsync(profile, raced, returnUrl, trustedDeviceToken, cancellationToken);
            }

            // 只有「提供者保證這個 email 已驗證」且「本站會員的 Email 也已驗證」，才能證明兩邊是同一個人而自動綁定；
            // #125 §5.11：LDAP 員工帳號永不自動綁定，一律回 link-required；
            // #225：Private Relay Email（is_private_email 或 @privaterelay.appleid.com）永不自動綁定。
            if (sameEmailMembers.Count > 1
                || sameEmail.AuthSource == AuthSources.Ldap
                || !profile.EmailVerified
                || profile.IsPrivateEmail
                || IsPrivateRelayDomain(email)
                || sameEmail.EmailVerifiedAt is null)
            {
                return new SocialLoginResult(SocialLoginOutcome.LinkRequired);
            }

            // 該會員已綁定同一提供者的另一個帳號：email 被回收再發的人不能因此接管這位會員。
            if (await dbContext.ExternalIdentities.AnyAsync(identity => identity.MemberId == sameEmail.Id && identity.Provider == profile.Provider && identity.Subject != profile.Subject, cancellationToken))
            {
                return new SocialLoginResult(SocialLoginOutcome.LinkRequired);
            }

            // 不能登入的會員（停權、未啟用）先拒絕，不寫入綁定。
            if (await this.RejectIfNotAllowedAsync(profile, sameEmail, cancellationToken) is { } rejected)
            {
                return rejected;
            }

            dbContext.ExternalIdentities.Add(new ExternalIdentity
            {
                Id = Guid.NewGuid(),
                MemberId = sameEmail.Id,
                Provider = profile.Provider,
                Subject = profile.Subject,
                LinkedAt = timeProvider.GetUtcNow(),
            });
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                dbContext.ChangeTracker.Clear();
                var winner = await this.FindMemberAsync(profile, cancellationToken);
                return winner is null ? new SocialLoginResult(SocialLoginOutcome.Failed) : await this.SignInExistingAsync(profile, winner, returnUrl, trustedDeviceToken, cancellationToken);
            }

            return await this.SignInExistingAsync(profile, sameEmail, returnUrl, trustedDeviceToken, cancellationToken);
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
            .AsNoTracking()
            .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject)
            .Join(dbContext.Members.AsNoTracking(), identity => identity.MemberId, member => member.Id, (_, member) => member)
            .SingleOrDefaultAsync(cancellationToken);

    // 與密碼登入同一組狀態規則（密碼退避與停用不影響社群登入）：停權、未啟用都拒絕並留下失敗紀錄（登入方式為提供者）；通過才更新最後登入時間。
    private async Task<SocialLoginResult> SignInExistingAsync(SocialProfile profile, Member member, string? returnUrl, string? trustedDeviceToken, CancellationToken cancellationToken)
    {
        if (await this.RejectIfNotAllowedAsync(profile, member, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var now = timeProvider.GetUtcNow();

        await dbContext.ExternalIdentities
            .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject)
            .ExecuteUpdateAsync(setters => setters.SetProperty(identity => identity.LastLoginAt, now), cancellationToken);

        // 社群帳號驗證的是「你是誰」，不能取代會員自己開啟的第二因子：未通過第二步前不建立 Session，
        // 改發與密碼登入相同的待驗證票證，由前端走既有的 POST /auth/login/two-factor 完成。
        var secondFactor = await challengeIssuer.EvaluateAsync(member, trustedDeviceToken, cancellationToken);
        if (secondFactor.Required)
        {
            var challenge = await challengeIssuer.IssueAsync(member, returnUrl, secondFactor, cancellationToken, viaSocial: true);
            return new SocialLoginResult(SocialLoginOutcome.TwoFactorRequired, member, challenge);
        }

        // 與密碼登入一致：不須第二步的成功登入清除失敗計數；須第二步時留待第二步成功後再清。
        await loginGuard.SucceededAsync(member.Id, cancellationToken);

        return new SocialLoginResult(SocialLoginOutcome.SignedIn, member);
    }

    // 停權、未啟用：拒絕並留下失敗紀錄（登入方式為提供者）；可以登入則回傳 null。
    private async Task<SocialLoginResult?> RejectIfNotAllowedAsync(SocialProfile profile, Member member, CancellationToken cancellationToken)
    {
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

        return null;
    }

    public static bool IsPrivateRelayDomain(string email) =>
        email.EndsWith("@privaterelay.appleid.com", StringComparison.OrdinalIgnoreCase);

    public static bool IsUsableEmail([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? email) =>
        !string.IsNullOrEmpty(email)
        && email.Length <= EmailMaxLength
        && EmailAttribute.IsValid(email)
        && !IdentityApi.Domain.ReservedEmailDomains.IsVoidInvalid(email);

    public static string DisplayNameFor(string? name, string email)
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
