using System.ComponentModel.DataAnnotations;
using System.Text;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum SocialLoginOutcome
{
    SignedIn,
    LinkRequired,
    MemberSuspended,
    Failed,
}

public sealed record SocialLoginResult(SocialLoginOutcome Outcome, Member? Member = null);

// 提供者回傳的資料一律視為不可信輸入：email 驗證格式與長度，名稱截斷到顯示名稱上限。
public sealed record SocialProfile(string Provider, string Subject, string? Email, bool EmailVerified, string? Name);

public class SocialLoginHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    private const int DisplayNameMaxLength = 50;
    private const int EmailMaxLength = 254;
    private static readonly EmailAddressAttribute EmailAttribute = new();

    public async Task<SocialLoginResult> HandleAsync(SocialProfile profile, CancellationToken cancellationToken)
    {
        var existing = await this.FindMemberAsync(profile, cancellationToken);
        if (existing is not null)
        {
            return ToSignIn(existing);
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
            return raced is null ? new SocialLoginResult(SocialLoginOutcome.LinkRequired) : ToSignIn(raced);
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
            return winner is null ? new SocialLoginResult(SocialLoginOutcome.Failed) : ToSignIn(winner);
        }

        return new SocialLoginResult(SocialLoginOutcome.SignedIn, member);
    }

    private Task<Member?> FindMemberAsync(SocialProfile profile, CancellationToken cancellationToken) =>
        dbContext.ExternalIdentities
            .Where(identity => identity.Provider == profile.Provider && identity.Subject == profile.Subject)
            .Join(dbContext.Members, identity => identity.MemberId, member => member.Id, (_, member) => member)
            .SingleOrDefaultAsync(cancellationToken);

    private static SocialLoginResult ToSignIn(Member member) => member.Status switch
    {
        MemberStatus.Active => new SocialLoginResult(SocialLoginOutcome.SignedIn, member),
        MemberStatus.Suspended => new SocialLoginResult(SocialLoginOutcome.MemberSuspended, member),
        _ => new SocialLoginResult(SocialLoginOutcome.Failed, member),
    };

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
