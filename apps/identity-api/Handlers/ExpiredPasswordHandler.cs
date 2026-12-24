using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

// #113：到期密碼通過登入驗證後，只能用短效、單次的票證設定新密碼。
public class ExpiredPasswordHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    PasswordChanger passwordChanger,
    TimeProvider timeProvider)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    // Payload＝「簽發當下的 Security Stamp|returnUrl」：戳記一變（重設、改密碼、管理員異動）票證即失效。
    public async Task<string> IssueAsync(Member member, string? returnUrl, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.ExpiredPasswordChange, now, cancellationToken);
        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.ExpiredPasswordChange,
            Payload = $"{member.SecurityStamp}|{returnUrl}",
            ExpiresAt = now + TokenLifetime,
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        return rawToken;
    }

    // 回傳 null 代表票證無效。
    public async Task<LoginResponse?> ChangeAsync(string changeToken, string newPassword, CancellationToken cancellationToken)
    {
        var token = await memberRepository.FindVerificationTokenByHashAsync(VerificationTokenHasher.Hash(changeToken), cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.ExpiredPasswordChange || token.UsedAt is not null
            || token.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return null;
        }

        var member = token.Member!;
        var parts = (token.Payload ?? string.Empty).Split('|', 2);
        var key = LoginSubject.Member(member.Id).Key;
        if (member.Status != MemberStatus.Active || parts[0] != member.SecurityStamp
            || await dbContext.LoginThrottles.AnyAsync(row => row.AccountKey == key && row.DisabledAt != null, cancellationToken))
        {
            return null;
        }

        try
        {
            await passwordChanger.ApplyAsync(
                member, newPassword, exceptSessionId: null, consume: token, AuditActions.PasswordChange, new { trigger = "expired" }, cancellationToken);
        }
        catch (PasswordTokenConsumedException)
        {
            return null;
        }

        var returnUrl = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
        return new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, returnUrl);
    }
}
