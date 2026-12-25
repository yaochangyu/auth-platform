using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.OAuth;

// 同一個服務內直接以 IdentityApiDbContext 讀會員（ADR 0013）；介面保留，日後若再拆服務只需替換此 Adapter。
// 會員資料的異動有三種：建立、Email 驗證（只寫 email_verified_at）、編輯個人檔案（寫 updated_at），故取三者最晚者。
public class DatabaseMemberDirectory(IdentityApiDbContext dbContext) : IMemberDirectory
{
    public async Task<MemberSnapshot?> GetAsync(Guid memberId, CancellationToken ct = default)
    {
        var row = await dbContext.Members
            .AsNoTracking()
            .Where(member => member.Id == memberId)
            .Select(member => new { member.SecurityStamp, member.Role, member.AuthSource, member.Email, member.DisplayName, member.EmailVerifiedAt, member.CreatedAt, member.UpdatedAt })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var updatedAt = new[] { row.CreatedAt, row.EmailVerifiedAt ?? row.CreatedAt, row.UpdatedAt ?? row.CreatedAt }.Max();
        var accountType = row.AuthSource == AuthSources.Ldap ? "employee" : "general";
        return new MemberSnapshot(row.SecurityStamp, row.Role, row.Email, row.DisplayName, row.EmailVerifiedAt is not null, updatedAt, accountType);
    }
}
