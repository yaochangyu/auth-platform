using System.Security.Cryptography;
using System.Text;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum SocialSignupOutcome
{
    Ok,
    InvalidTicket,
    InvalidEmail,
    EmailTaken,
    RateLimited,
    InvalidCode,
}

public sealed record IssuedSignupTicket(string Ticket, string Nonce);

public sealed record SocialSignupResult(SocialSignupOutcome Outcome, int RetryAfterSeconds = 0, Member? Member = null, string? ReturnUrl = null, string? Provider = null);

// 社群登入拿不到可用 email 時的補填流程：發票證 → 寄驗證碼 → 驗證通過才建立「Email 已驗證」的無密碼會員並綁定社群身分。
public class SocialSignupHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider, IDataProtectionProvider dataProtection, IConfiguration? configuration = null)
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendInterval = TimeSpan.FromMinutes(1);
    public const int MaxFailedAttempts = 5;
    public const string MailSubject = "社群登入 Email 驗證碼";

    private IDataProtector Protector => dataProtection.CreateProtector("SocialSignup.Ticket");

    // Cookie 名稱由票證字串推得，同一個瀏覽器同時有多張票證也不會互相覆蓋。
    public static string NonceCookieName(string ticketToken) =>
        "SocialSignup-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticketToken)))[..16];

    public async Task<IssuedSignupTicket> IssueTicketAsync(SocialProfile profile, string? returnUrl, CancellationToken cancellationToken)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var ticket = new SocialSignupTicket
        {
            NonceHash = NonceHashOf(nonce),
            Id = Guid.NewGuid(),
            Provider = profile.Provider,
            Subject = profile.Subject,
            Name = profile.Name,
            ReturnUrl = returnUrl,
            ExpiresAt = timeProvider.GetUtcNow() + TicketLifetime,
        };
        dbContext.SocialSignupTickets.Add(ticket);
        await dbContext.SaveChangesAsync(cancellationToken);
        return new IssuedSignupTicket(this.Protector.Protect(ticket.Id.ToString("N")), nonce);
    }

    public async Task<SocialSignupResult> SendCodeAsync(string ticketToken, string? nonce, string? rawEmail, CancellationToken cancellationToken)
    {
        var ticket = await this.ResolveAsync(ticketToken, nonce, cancellationToken);
        if (ticket is null)
        {
            return new SocialSignupResult(SocialSignupOutcome.InvalidTicket);
        }

        var email = rawEmail?.Trim();
        if (!SocialLoginHandler.IsUsableEmail(email))
        {
            return new SocialSignupResult(SocialSignupOutcome.InvalidEmail);
        }

        // 這個社群帳號已經建立過會員（例如重放回呼拿到第二張票證）：不再寄信，回 409。
        if (await dbContext.ExternalIdentities.AnyAsync(identity => identity.Provider == ticket.Provider && identity.Subject == ticket.Subject, cancellationToken))
        {
            return new SocialSignupResult(SocialSignupOutcome.EmailTaken);
        }

        var now = timeProvider.GetUtcNow();
        var loweredEmail = email!.ToLowerInvariant();
        var cooldownKey = ForgotPasswordHandler.HashEmail("social-signup:" + loweredEmail);
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 鎖順序：補填冷卻 → 票證列 → 會員列 → registration_tokens；單一敘述原子判定，被拒時不提交且不動票證。
        if (!await RegisterMemberHandler.TryAcquireRegistrationCooldownAsync(dbContext, cooldownKey, now, cancellationToken))
        {
            var requestedAt = await dbContext.RegistrationCooldowns.AsNoTracking()
                .Where(cooldown => cooldown.EmailHash == cooldownKey)
                .Select(cooldown => (DateTimeOffset?)cooldown.RequestedAt)
                .SingleOrDefaultAsync(cancellationToken);
            return new SocialSignupResult(SocialSignupOutcome.RateLimited, RetryAfterSeconds(requestedAt, now));
        }

        var existingMember = await dbContext.Members.AsNoTracking()
            .SingleOrDefaultAsync(member => member.Email.ToLower() == loweredEmail, cancellationToken);
        var codeHash = existingMember is null ? Hash(ticket.Id, email!, code) : null;

        // 條件式更新：並行的寄送請求只有一個能通過一分鐘限制；新碼（或已註冊時的 null）取代舊碼。
        var updated = await dbContext.SocialSignupTickets
            .Where(candidate => candidate.Id == ticket.Id && candidate.UsedAt == null && (candidate.CodeSentAt == null || candidate.CodeSentAt <= now - ResendInterval))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(candidate => candidate.Email, email)
                    .SetProperty(candidate => candidate.CodeHash, codeHash)
                    .SetProperty(candidate => candidate.CodeSentAt, now)
                    .SetProperty(candidate => candidate.CodeExpiresAt, now + CodeLifetime)
                    .SetProperty(candidate => candidate.FailedAttempts, 0),
                cancellationToken);
        if (updated == 0)
        {
            var sentAt = await dbContext.SocialSignupTickets.AsNoTracking().Where(candidate => candidate.Id == ticket.Id).Select(candidate => candidate.CodeSentAt).SingleAsync(cancellationToken);
            return new SocialSignupResult(SocialSignupOutcome.RateLimited, RetryAfterSeconds(sentAt, now));
        }

        if (existingMember is not null)
        {
            // 比照 #127：票證列 → 會員列 → registration_tokens；先鎖並重查 Email 與狀態，避免與作廢 Email／register／forgot 併發不一致。
            await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {existingMember.Id} for update", cancellationToken);
            existingMember = await dbContext.Members.AsNoTracking()
                .SingleOrDefaultAsync(member => member.Id == existingMember.Id, cancellationToken);
            if (existingMember is not null && !string.Equals(existingMember.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                existingMember = await dbContext.Members.AsNoTracking()
                    .SingleOrDefaultAsync(member => member.Email.ToLower() == loweredEmail, cancellationToken);
            }

            if (existingMember is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new SocialSignupResult(SocialSignupOutcome.Ok);
            }
        }

        var publicBaseUrl = (configuration?["Auth:PublicBaseUrl"] ?? "https://auth.1111.com.tw").TrimEnd('/');
        if (existingMember is null)
        {
            dbContext.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = email!,
                Subject = MailSubject,
                Body = $"您的 Email 驗證碼為：{code}（10 分鐘內有效，請勿告訴任何人）。若不是您本人操作，請忽略這封信。",
                CreatedAt = now,
            });
        }
        else if (existingMember.Status == MemberStatus.Pending && existingMember.AuthSource != AuthSources.Ldap)
        {
            await RegisterMemberHandler.IssueRegistrationVerificationAsync(dbContext, existingMember.Email, publicBaseUrl, now, cancellationToken);
        }
        else
        {
            dbContext.OutboxMessages.Add(RegisterMemberHandler.BuildExistingAccountMessage(existingMember.Email, publicBaseUrl, now));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SocialSignupResult(SocialSignupOutcome.Ok);
    }

    public async Task<SocialSignupResult> VerifyAsync(string ticketToken, string? nonce, string? rawEmail, string? code, CancellationToken cancellationToken)
    {
        var ticket = await this.ResolveAsync(ticketToken, nonce, cancellationToken);
        if (ticket is null)
        {
            return new SocialSignupResult(SocialSignupOutcome.InvalidTicket);
        }

        var email = rawEmail?.Trim();
        if (!SocialLoginHandler.IsUsableEmail(email))
        {
            return new SocialSignupResult(SocialSignupOutcome.InvalidCode);
        }

        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 核銷：條件式更新，驗證碼雜湊綁定票證與 Email；同一張票證並行送出時只有一個請求能成功。
        var hash = Hash(ticket.Id, email!, code ?? string.Empty);
        var consumed = await dbContext.SocialSignupTickets
            .Where(candidate => candidate.Id == ticket.Id && candidate.UsedAt == null && candidate.ExpiresAt > now
                && candidate.CodeHash == hash && candidate.CodeExpiresAt > now && candidate.FailedAttempts < MaxFailedAttempts)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.UsedAt, now), cancellationToken);
        if (consumed == 0)
        {
            await dbContext.SocialSignupTickets
                .Where(candidate => candidate.Id == ticket.Id && candidate.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.FailedAttempts, candidate => candidate.FailedAttempts + 1), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new SocialSignupResult(SocialSignupOutcome.InvalidCode);
        }

        // 驗證期間 Email 被別人先註冊、或社群身分已綁定到別的會員：整個交易回復（票證維持可用），回 409。
        if (await IsEmailTakenAsync(email!, cancellationToken)
            || await dbContext.ExternalIdentities.AnyAsync(identity => identity.Provider == ticket.Provider && identity.Subject == ticket.Subject, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SocialSignupResult(SocialSignupOutcome.EmailTaken);
        }

        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email!,
            DisplayName = SocialLoginHandler.DisplayNameFor(ticket.Name, email!),
            Status = MemberStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = now,
            CreatedAt = now,
        };
        dbContext.Members.Add(member);
        dbContext.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            Provider = ticket.Provider,
            Subject = ticket.Subject,
            LinkedAt = now,
            LastLoginAt = now,
        });

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new SocialSignupResult(SocialSignupOutcome.EmailTaken);
        }

        return new SocialSignupResult(SocialSignupOutcome.Ok, Member: member, ReturnUrl: ticket.ReturnUrl, Provider: ticket.Provider);
    }

    private Task<bool> IsEmailTakenAsync(string email, CancellationToken cancellationToken)
    {
        var lowered = email.ToLowerInvariant();
        return dbContext.Members.AnyAsync(member => member.Email.ToLower() == lowered, cancellationToken);
    }

    // 票證必須能解密、存在、未使用、未過期；其餘一律當作無效，不洩漏原因。
    private async Task<SocialSignupTicket?> ResolveAsync(string ticketToken, string? nonce, CancellationToken cancellationToken)
    {
        Guid id;
        try
        {
            if (!Guid.TryParseExact(this.Protector.Unprotect(ticketToken), "N", out id))
            {
                return null;
            }
        }
        catch (CryptographicException)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var nonceHash = NonceHashOf(nonce ?? string.Empty);
        return await dbContext.SocialSignupTickets.AsNoTracking()
            .SingleOrDefaultAsync(ticket => ticket.Id == id && ticket.NonceHash == nonceHash && ticket.UsedAt == null && ticket.ExpiresAt > now, cancellationToken);
    }

    private static int RetryAfterSeconds(DateTimeOffset? sentAt, DateTimeOffset now) =>
        sentAt is null
            ? (int)ResendInterval.TotalSeconds
            : Math.Clamp((int)Math.Ceiling((sentAt.Value + ResendInterval - now).TotalSeconds), 1, (int)ResendInterval.TotalSeconds);

    private static string NonceHashOf(string nonce) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("nonce:" + nonce)));

    private static string Hash(Guid ticketId, string email, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{ticketId:N}:{email.ToLowerInvariant()}:{code}")));
}
