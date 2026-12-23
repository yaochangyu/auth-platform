using System.Security.Cryptography;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public enum SetPasswordOutcome
{
    Ok,
    MemberNotFound,
    AlreadySet,
    EmailNotVerified,
    RateLimited,
    InvalidCode,
}

public sealed record SetPasswordResult(SetPasswordOutcome Outcome, int RetryAfterSeconds = 0, Member? Member = null);

// 社群登入建立的無密碼會員，以寄到 Email 的 6 位數驗證碼設定密碼（不需要舊密碼）。
// 驗證碼存在 VerificationToken（只存雜湊；Payload 記錄錯誤次數），每位會員同時只有一個有效碼。
public class SetPasswordHandler(
    LoginGuard loginGuard,
    IMemberRepository memberRepository,
    IConnectedAppRepository connectedApps,
    IPasswordHasher<Member> passwordHasher,
    SessionStore sessionStore,
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendInterval = TimeSpan.FromMinutes(1);
    public const int MaxFailedAttempts = 5;
    public const string MailSubject = "設定密碼驗證碼";

    public async Task<SetPasswordResult> SendCodeAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(memberId, cancellationToken);

        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return new SetPasswordResult(SetPasswordOutcome.MemberNotFound);
        }

        if (!string.IsNullOrEmpty(member.PasswordHash))
        {
            return new SetPasswordResult(SetPasswordOutcome.AlreadySet);
        }

        if (member.EmailVerifiedAt is null)
        {
            return new SetPasswordResult(SetPasswordOutcome.EmailNotVerified);
        }

        var now = timeProvider.GetUtcNow();
        var latest = await memberRepository.FindLatestVerificationTokenAsync(memberId, VerificationTokenPurpose.SetPassword, cancellationToken);
        if (latest is not null && now - latest.CreatedAt < ResendInterval)
        {
            return new SetPasswordResult(SetPasswordOutcome.RateLimited, Math.Clamp((int)Math.Ceiling((latest.CreatedAt + ResendInterval - now).TotalSeconds), 1, (int)ResendInterval.TotalSeconds));
        }

        // 新碼取代舊碼：舊碼立即失效。
        await memberRepository.InvalidateAsync(memberId, VerificationTokenPurpose.SetPassword, now, cancellationToken);
        // TokenHash 有唯一索引：新碼不能與這位會員先前（含已作廢）的任何碼相同。
        var usedHashes = await dbContext.VerificationTokens.AsNoTracking()
            .Where(token => token.MemberId == memberId && token.Purpose == VerificationTokenPurpose.SetPassword)
            .Select(token => token.TokenHash)
            .ToListAsync(cancellationToken);
        string code;
        do
        {
            code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        }
        while (usedHashes.Contains(Hash(memberId, code)));

        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TokenHash = Hash(memberId, code),
            Purpose = VerificationTokenPurpose.SetPassword,
            Payload = "0",
            ExpiresAt = now + CodeLifetime,
            CreatedAt = now,
        });
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = MailSubject,
            Body = $"您的設定密碼驗證碼為：{code}（10 分鐘內有效，請勿告訴任何人）。若不是您本人操作，請立即聯絡客服。",
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SetPasswordResult(SetPasswordOutcome.Ok);
    }

    public async Task<SetPasswordResult> SetAsync(Guid memberId, Guid currentSessionId, SetPasswordRequestData request, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(memberId, cancellationToken);

        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return new SetPasswordResult(SetPasswordOutcome.MemberNotFound);
        }

        if (!string.IsNullOrEmpty(member.PasswordHash))
        {
            return new SetPasswordResult(SetPasswordOutcome.AlreadySet);
        }

        var now = timeProvider.GetUtcNow();
        var token = (await memberRepository.FindActiveVerificationTokensAsync(memberId, VerificationTokenPurpose.SetPassword, cancellationToken))
            .Where(candidate => candidate.ExpiresAt > now)
            .OrderByDescending(candidate => candidate.CreatedAt)
            .FirstOrDefault();
        if (token is null)
        {
            return new SetPasswordResult(SetPasswordOutcome.InvalidCode);
        }

        var failed = int.TryParse(token.Payload, out var parsed) ? parsed : 0;
        if (failed >= MaxFailedAttempts || token.TokenHash != Hash(memberId, request.Code))
        {
            // 錯誤累計；達上限即作廢，之後連正確的碼也不能用，需重新寄送。
            failed++;
            token.Payload = failed.ToString();
            if (failed >= MaxFailedAttempts)
            {
                token.UsedAt = now;
            }

            await memberRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new SetPasswordResult(SetPasswordOutcome.InvalidCode);
        }

        token.UsedAt = now;
        member.PasswordHash = passwordHasher.HashPassword(member, request.NewPassword);

        // 與變更密碼一致：輪替 Security Stamp、撤銷其他 Session（目前這台由 Controller 以新戳記重新發行）、
        // 清除信任裝置與待確認的 Email 變更、撤銷已授權應用程式的 Token。
        member.SecurityStamp = Guid.NewGuid().ToString("N");
        await sessionStore.StageRevokeForMemberAsync(member.Id, currentSessionId, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, now, cancellationToken);
        await memberRepository.RemoveTrustedDevicesAsync(member.Id, cancellationToken);
        await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);
        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await loginGuard.ClearAsync(member.Id, cancellationToken);
        return new SetPasswordResult(SetPasswordOutcome.Ok, Member: member);
    }

    // 同一位會員的寄送與設定一次只處理一個：限流判斷與「驗證碼只能用一次」才不會被並行請求繞過。
    private Task LockAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"set-password:" + memberId:N}))", cancellationToken);

    private static string Hash(Guid memberId, string code) =>
        VerificationTokenHasher.Hash($"set-password:{memberId:N}:{code}");
}

public sealed record SetPasswordRequestData(string Code, string NewPassword);
