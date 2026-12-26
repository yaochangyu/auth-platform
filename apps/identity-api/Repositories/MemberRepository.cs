using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Repositories;

public class MemberRepository(IdentityApiDbContext dbContext) : IMemberRepository
{
    public Task<Member?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        // D5：保留 lower(email) 索引命中，同時維持原本的大小寫完全相符語意。
        var normalized = email.ToLowerInvariant();
        return dbContext.Members.SingleOrDefaultAsync(
            member => member.Email.ToLower() == normalized && member.Email == email,
            cancellationToken);
    }

    public Task<Member?> FindByEmailIgnoreCaseAsync(string email, CancellationToken cancellationToken)
    {
        // #125：lower(email) 已為唯一索引，直接單筆查詢。
        return dbContext.Members.SingleOrDefaultAsync(member => member.Email.ToLower() == email.ToLower(), cancellationToken);
    }

    public Task<Member?> FindByPhoneAsync(string phoneNumber, CancellationToken cancellationToken)
    {
        // 只認「已驗證」的手機：未驗證的號碼（註冊時填寫）不代表擁有者，不能拿來登入，也不獨占號碼。
        return dbContext.Members.SingleOrDefaultAsync(member => member.PhoneNumber == phoneNumber && member.PhoneVerifiedAt != null, cancellationToken);
    }

    public async Task ClearUnverifiedPhoneHoldersAsync(string phoneNumber, Guid exceptMemberId, CancellationToken cancellationToken)
    {
        // 某會員驗證並綁定該號碼後，其他會員上未驗證的同號碼失效（只改追蹤中的實體，由呼叫端的 SaveChanges 一併提交）。
        var holders = await dbContext.Members
            .Where(member => member.PhoneNumber == phoneNumber && member.PhoneVerifiedAt == null && member.Id != exceptMemberId)
            .ToListAsync(cancellationToken);
        foreach (var holder in holders)
        {
            holder.PhoneNumber = null;
        }
    }

    public Task<Member?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        return dbContext.Members.SingleOrDefaultAsync(member => member.Id == id, cancellationToken);
    }

    public Task<VerificationToken?> FindVerificationTokenByHashAsync(string tokenHash, CancellationToken cancellationToken)
    {
        return dbContext.VerificationTokens
            .Include(verificationToken => verificationToken.Member)
            .SingleOrDefaultAsync(verificationToken => verificationToken.TokenHash == tokenHash, cancellationToken);
    }

    public Task<bool> IsVerificationTokenUsedAsync(Guid tokenId, CancellationToken cancellationToken)
    {
        return dbContext.VerificationTokens.AnyAsync(verificationToken => verificationToken.Id == tokenId && verificationToken.UsedAt != null, cancellationToken);
    }

    public Task<List<VerificationToken>> FindActiveVerificationTokensAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken)
    {
        return dbContext.VerificationTokens
            .Where(token => token.MemberId == memberId && token.Purpose == purpose && token.UsedAt == null)
            .ToListAsync(cancellationToken);
    }

    public Task<VerificationToken?> FindLatestVerificationTokenAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken)
    {
        return dbContext.VerificationTokens
            .Where(token => token.MemberId == memberId && token.Purpose == purpose)
            .OrderByDescending(token => token.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public void AddMember(Member member)
    {
        dbContext.Members.Add(member);
    }

    public void AddVerificationToken(VerificationToken verificationToken)
    {
        dbContext.VerificationTokens.Add(verificationToken);
    }

    public void AddTrustedDevice(TrustedDevice trustedDevice)
    {
        dbContext.TrustedDevices.Add(trustedDevice);
    }

    public Task<bool> IsTrustedDeviceAsync(Guid memberId, string tokenHash, DateTimeOffset now, CancellationToken cancellationToken) =>
        dbContext.TrustedDevices.AnyAsync(device => device.MemberId == memberId && device.TokenHash == tokenHash && device.ExpiresAt > now, cancellationToken);

    public async Task RemoveTrustedDevicesAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.TrustedDevices.RemoveRange(await dbContext.TrustedDevices.Where(device => device.MemberId == memberId).ToListAsync(cancellationToken));

    public void AddOutboxMessage(OutboxMessage outboxMessage)
    {
        dbContext.OutboxMessages.Add(outboxMessage);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        return dbContext.SaveChangesAsync(cancellationToken);
    }
}
