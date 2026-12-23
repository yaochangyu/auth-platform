using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityApi.Tests.Support;

// 直接讀寫帳號累計（login_throttles）：鍵與正式程式相同（存在的會員用 Id，否則用識別字串雜湊）。
public static class LoginThrottleData
{
    public static async Task<string> KeyAsync(IdentityApiWebApplicationFactory factory, string identifier)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var id = await db.Members.Where(member => member.Email == identifier).Select(member => (Guid?)member.Id).SingleOrDefaultAsync();
        return id is { } memberId ? LoginSubject.Member(memberId).Key : LoginSubject.Unknown(identifier).Key;
    }

    public static async Task<LoginThrottle?> FindAsync(IdentityApiWebApplicationFactory factory, string identifier)
    {
        var key = await KeyAsync(factory, identifier);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.LoginThrottles.AsNoTracking().SingleOrDefaultAsync(row => row.AccountKey == key);
    }

    public static async Task<int> FailedCountAsync(IdentityApiWebApplicationFactory factory, string identifier) =>
        (await FindAsync(factory, identifier))?.FailedCount ?? 0;

    // failedCount 是絕對值；不推進時鐘、不動任何 IP 的退避。
    public static async Task SetAsync(IdentityApiWebApplicationFactory factory, string identifier, int failedCount, bool disabled = false)
    {
        var key = await KeyAsync(factory, identifier);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var row = await db.LoginThrottles.SingleOrDefaultAsync(candidate => candidate.AccountKey == key);
        if (row is null)
        {
            db.LoginThrottles.Add(row = new LoginThrottle { AccountKey = key });
        }

        row.FailedCount = failedCount;
        row.DisabledAt = disabled ? factory.TimeProvider.GetUtcNow() : null;
        row.LastFailureAt = factory.TimeProvider.GetUtcNow();
        await db.SaveChangesAsync();
    }
}
