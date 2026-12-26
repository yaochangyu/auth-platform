using System.Security.Cryptography;
using System.Text;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

// ADR-0012：Email 驗證碼的寄送與核銷。每位會員只有一筆驗證碼（新碼取代舊碼），只存雜湊，單次使用。
public class EmailOtpHandler(IdentityApiDbContext dbContext, IMemberRepository memberRepository, TimeProvider timeProvider)
{
    public const string Subject = "二階段驗證碼";
    public static readonly TimeSpan ResendInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int MaxFailedAttempts = 5;

    // 寄出驗證碼；一分鐘內寄過回 RetryAfter 秒數。信件與驗證碼同一個交易寫入（Transactional Outbox）。
    public async Task<int?> SendAsync(Member member, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        var hash = Hash(member.Id, code);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 條件式更新：並行的寄碼請求只有一個能通過一分鐘限制。
        var updated = await dbContext.EmailOtps
            .Where(otp => otp.MemberId == member.Id && otp.SentAt <= now - ResendInterval)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(otp => otp.CodeHash, hash)
                    .SetProperty(otp => otp.SentAt, now)
                    .SetProperty(otp => otp.ExpiresAt, now + Lifetime)
                    .SetProperty(otp => otp.UsedAt, (DateTimeOffset?)null)
                    .SetProperty(otp => otp.FailedAttempts, 0),
                cancellationToken);

        if (updated == 0)
        {
            var sentAt = await dbContext.EmailOtps.AsNoTracking().Where(otp => otp.MemberId == member.Id).Select(otp => (DateTimeOffset?)otp.SentAt).SingleOrDefaultAsync(cancellationToken);
            if (sentAt is not null)
            {
                return Math.Clamp((int)Math.Ceiling((sentAt.Value + ResendInterval - now).TotalSeconds), 1, (int)ResendInterval.TotalSeconds);
            }

            dbContext.EmailOtps.Add(new EmailOtp { MemberId = member.Id, CodeHash = hash, SentAt = now, ExpiresAt = now + Lifetime });
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // 並行的另一個請求剛好先建立了第一筆。
                return (int)ResendInterval.TotalSeconds;
            }
        }

        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = Subject,
            Body = $"您的二階段驗證碼為：{code}（10 分鐘內有效，請勿告訴任何人）。若不是您本人操作，請立即變更密碼。",
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    // 核銷驗證碼：條件式更新，同一個碼只有一個請求能成功。
    public async Task<bool> TryConsumeAsync(Guid memberId, string code, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hash = Hash(memberId, code);
        return await dbContext.EmailOtps
            .Where(otp => otp.MemberId == memberId && otp.CodeHash == hash && otp.UsedAt == null && otp.ExpiresAt > now && otp.FailedAttempts < MaxFailedAttempts)
            .ExecuteUpdateAsync(setters => setters.SetProperty(otp => otp.UsedAt, now), cancellationToken) == 1;
    }

    // 作廢該會員目前的驗證碼（Email 變更後，寄到舊信箱的碼不得再使用）。
    // 只排入刪除，由呼叫端的 SaveChanges 一併提交（Email 變更失敗時不會誤刪）。
    public async Task StageDiscardAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.EmailOtps.RemoveRange(await dbContext.EmailOtps.Where(otp => otp.MemberId == memberId).ToListAsync(cancellationToken));

    // 輸入錯誤（綁定、登入、管理操作皆同）：累計次數，達上限即作廢該碼，避免並行請求在退避生效前無限猜測。
    public async Task RegisterFailedAttemptAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await dbContext.EmailOtps
            .Where(otp => otp.MemberId == memberId && otp.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(otp => otp.FailedAttempts, otp => otp.FailedAttempts + 1), cancellationToken);
        await dbContext.EmailOtps
            .Where(otp => otp.MemberId == memberId && otp.UsedAt == null && otp.FailedAttempts >= MaxFailedAttempts)
            .ExecuteUpdateAsync(setters => setters.SetProperty(otp => otp.UsedAt, now), cancellationToken);
    }

    private static string Hash(Guid memberId, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{memberId:N}:{code}")));
}
