using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MemberApi.Repositories;

public class MemberRepository(MemberApiDbContext dbContext) : IMemberRepository
{
    public Task<Member?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        return dbContext.Members.SingleOrDefaultAsync(member => member.Email == email, cancellationToken);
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

    public async Task<PasswordAttemptResult> AttemptPasswordAsync(Guid memberId, Func<bool> verifyPassword, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var current = await dbContext.Database
            .SqlQuery<LoginLockoutState>($"select failed_login_attempts, lockout_end_at from members where id = {memberId} for update")
            .Cast<LoginLockoutState?>()
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return new PasswordAttemptResult(PasswordAttemptOutcome.Failed, LoginLockoutPolicy.Cleared);
        }

        if (LoginLockoutPolicy.IsLocked(current, now))
        {
            return new PasswordAttemptResult(PasswordAttemptOutcome.Locked, current);
        }

        if (verifyPassword())
        {
            return new PasswordAttemptResult(PasswordAttemptOutcome.Verified, current);
        }

        var next = LoginLockoutPolicy.RegisterFailure(current, now);
        await dbContext.Database.ExecuteSqlAsync(
            $"update members set failed_login_attempts = {next.FailedLoginAttempts}, lockout_end_at = {next.LockoutEndAt} where id = {memberId}",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PasswordAttemptResult(PasswordAttemptOutcome.Failed, next);
    }

    public async Task<PasswordAttemptResult> AttemptSecondFactorAsync(Guid memberId, Func<Task<bool>> verifySecondFactor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 驗證中的資料庫寫入（消耗 TOTP 步進／驗證碼／復原碼）與計數在同一個交易，成功時一併提交。
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var current = await dbContext.Database
            .SqlQuery<LoginLockoutState>($"select failed_login_attempts, lockout_end_at from members where id = {memberId} for update")
            .Cast<LoginLockoutState?>()
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return new PasswordAttemptResult(PasswordAttemptOutcome.Failed, LoginLockoutPolicy.Cleared);
        }

        if (LoginLockoutPolicy.IsLocked(current, now))
        {
            return new PasswordAttemptResult(PasswordAttemptOutcome.Locked, current);
        }

        if (await verifySecondFactor())
        {
            await transaction.CommitAsync(cancellationToken);
            return new PasswordAttemptResult(PasswordAttemptOutcome.Verified, current);
        }

        var next = LoginLockoutPolicy.RegisterFailure(current, now);
        await dbContext.Database.ExecuteSqlAsync(
            $"update members set failed_login_attempts = {next.FailedLoginAttempts}, lockout_end_at = {next.LockoutEndAt} where id = {memberId}",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PasswordAttemptResult(PasswordAttemptOutcome.Failed, next);
    }

    public async Task<LoginLockoutState?> RegisterFailedLoginAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // FOR UPDATE 列鎖只在交易內有效：鎖定→讀取→政策計算→寫回須原子完成，防止並行失敗計數 Lost Update。
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var current = await dbContext.Database
            .SqlQuery<LoginLockoutState>($"select failed_login_attempts, lockout_end_at from members where id = {memberId} for update")
            .Cast<LoginLockoutState?>()
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return null;
        }

        var next = LoginLockoutPolicy.RegisterFailure(current, now);
        await dbContext.Database.ExecuteSqlAsync(
            $"update members set failed_login_attempts = {next.FailedLoginAttempts}, lockout_end_at = {next.LockoutEndAt} where id = {memberId}",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return next;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        return dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task RevokeAllOAuthGrantsForMemberAsync(Guid memberId, CancellationToken cancellationToken)
    {
        try
        {
            var subject = memberId.ToString();
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE openiddict_tokens SET status = 'revoked' WHERE subject = {subject} AND status = 'valid'",
                cancellationToken);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE openiddict_authorizations SET status = 'revoked' WHERE subject = {subject} AND status = 'valid'",
                cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // 在獨立環境或 auth-server 資料表尚未建立時略過
        }
    }

    public async Task RevokeAllTokensForMemberAsync(Guid memberId, CancellationToken cancellationToken)
    {
        try
        {
            var subject = memberId.ToString();
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE openiddict_tokens SET status = 'revoked' WHERE subject = {subject} AND status = 'valid'",
                cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // 在獨立測試環境或 auth-server 資料表尚未建立時略過
        }
    }
}
