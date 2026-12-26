using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityApi.Tests.Support;

// 已連結應用程式來自授權伺服器（已併入 identity-api）的 OpenIddict 資料表。
// 資料表由 TestRunHooks 套用真正的 migration 建立，這裡直接以 SQL 塞測試資料。
public static class ConnectedAppSeeder
{
    public record SeededGrant(Guid Id, string TokenId);

    public static async Task<SeededGrant> SeedGrantAsync(
        IdentityApiWebApplicationFactory factory,
        Guid memberId,
        string appName,
        string type = "permanent",
        string status = "valid")
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var applicationId = Guid.NewGuid().ToString();
        var grantId = Guid.NewGuid();
        var tokenId = Guid.NewGuid().ToString();
        var subject = memberId.ToString();
        var now = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlAsync($"insert into openiddict_applications (id, client_id, display_name) values ({applicationId}, {"app_" + Guid.NewGuid().ToString("N")}, {appName})");
        await db.Database.ExecuteSqlAsync($"insert into openiddict_authorizations (id, application_id, creation_date, scopes, status, subject, type) values ({grantId.ToString()}, {applicationId}, {now}, '[\"openid\",\"profile\"]', {status}, {subject}, {type})");
        await db.Database.ExecuteSqlAsync($"insert into openiddict_tokens (id, authorization_id, creation_date, status, subject) values ({tokenId}, {grantId.ToString()}, {now}, 'valid', {subject})");
        return new SeededGrant(grantId, tokenId);
    }
}
