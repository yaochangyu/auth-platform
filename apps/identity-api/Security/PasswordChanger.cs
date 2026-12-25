using System.Data.Common;
using IdentityApi.Directories;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 新密碼與目前或前 3 次相同：轉成 400。
public class PasswordReusedException() : Exception("新密碼沿用了舊密碼");

// 權杖在取得會員列鎖後已被別的請求用掉。
public class PasswordTokenConsumedException() : Exception("權杖已被使用");

// 「改掉既有會員密碼」的唯一入口（變更、重設、到期變更、首次設定）：
// 鎖會員列 → 比對舊密碼 → 密碼、歷史、撤銷 Session、稽核、撤銷第三方 Token，同一交易提交。
public class PasswordChanger(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    IConnectedAppRepository connectedApps,
    IPasswordHasher<Member> passwordHasher,
    IDirectoryAccounts directoryAccounts,
    SessionStore sessionStore,
    SecurityAudit audit,
    TimeProvider timeProvider)
{
    public Task ApplyAsync(
        Member member,
        string newPassword,
        Guid? exceptSessionId,
        VerificationToken? consume,
        string auditAction,
        object details,
        CancellationToken cancellationToken) =>
        this.ApplyAsync(member, null, newPassword, exceptSessionId, consume, auditAction, details, cancellationToken);

    public async Task ApplyAsync(
        Member member,
        string? currentPasswordForLdap,
        string newPassword,
        Guid? exceptSessionId,
        VerificationToken? consume,
        string auditAction,
        object details,
        CancellationToken cancellationToken,
        bool verifyEmail = false)
    {
        var now = timeProvider.GetUtcNow();
        // 設定密碼流程自帶交易（advisory lock），沿用它。
        var ambient = dbContext.Database.CurrentTransaction;
        await using var owned = ambient is null ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;

        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {member.Id} for update", cancellationToken);
        await dbContext.Entry(member).ReloadAsync(cancellationToken);

        if (verifyEmail && member.EmailVerifiedAt is null)
        {
            member.EmailVerifiedAt = now;
        }

        var isLdap = member.AuthSource == AuthSources.Ldap;

        if (!isLdap)
        {
            var history = await dbContext.PasswordHistories
                .Where(entry => entry.MemberId == member.Id)
                .OrderByDescending(entry => entry.CreatedAt)
                .ToListAsync(cancellationToken);
            var currentHash = member.PasswordHash;
            if (history.Take(PasswordPolicy.HistorySize).Select(entry => entry.PasswordHash).Prepend(currentHash)
                .Any(hash => !string.IsNullOrEmpty(hash) && passwordHasher.VerifyHashedPassword(member, hash, newPassword) != PasswordVerificationResult.Failed))
            {
                throw new PasswordReusedException();
            }

            if (!string.IsNullOrEmpty(currentHash))
            {
                dbContext.PasswordHistories.Add(new PasswordHistory { Id = Guid.NewGuid(), MemberId = member.Id, PasswordHash = currentHash, CreatedAt = now });
                dbContext.PasswordHistories.RemoveRange(history.Skip(PasswordPolicy.HistorySize - 1));
            }

            member.PasswordHash = passwordHasher.HashPassword(member, newPassword);
            member.PasswordChangedAt = now;
        }

        if (consume is not null)
        {
            var used = await dbContext.VerificationTokens
                .Where(token => token.Id == consume.Id && token.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now), cancellationToken);
            if (used == 0)
            {
                throw new PasswordTokenConsumedException();
            }
        }

        // ADR-0002：刷新安全戳記使歷史 Cookie 失效；ADR-0012：撤銷 Session（可保留目前這台）。
        member.SecurityStamp = Guid.NewGuid().ToString("N");
        await sessionStore.StageRevokeForMemberAsync(member.Id, exceptSessionId, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, now, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.ExpiredPasswordChange, now, cancellationToken);
        await memberRepository.RemoveTrustedDevicesAsync(member.Id, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            await audit.WriteAsync(dbContext, member.Id, auditAction, details, cancellationToken);
        }
        catch (DbException exception)
        {
            // 稽核寫不進去就整筆回復（#113）。
            throw new AuditUnavailableException(exception);
        }

        // 放在最後，縮短持有 Token 列鎖的時間。
        await connectedApps.RevokeAllTokensAsync(member.Id, cancellationToken);

        if (isLdap)
        {
            // §5.1 兩邊寫入順序：資料庫交易寫完稽核與撤銷後再呼叫 LDAP；LDAP 失敗則交易自動回復。
            // D2：從送出 LDAP 寫入起直到提交改用 CancellationToken.None，避免用戶端斷線造成 LDAP 已改但資料庫整筆回復。
            var changedAt = currentPasswordForLdap is not null
                ? await directoryAccounts.ChangeOwnPasswordAsync(member, currentPasswordForLdap, newPassword, CancellationToken.None)
                : await directoryAccounts.SetPasswordAsync(member, newPassword, mustChange: false, CancellationToken.None);
            member.PasswordChangedAt = changedAt ?? timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }

        if (owned is not null)
        {
            await owned.CommitAsync(isLdap ? CancellationToken.None : cancellationToken);
        }
        else
        {
            await ambient!.CommitAsync(isLdap ? CancellationToken.None : cancellationToken);
        }
    }
}
