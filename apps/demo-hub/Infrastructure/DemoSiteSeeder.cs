using DemoHub.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DemoHub.Infrastructure;

public static class DemoSiteSeeder
{
    public static async Task SeedAsync(
        DemoHubDbContext db,
        SecretProtector protector,
        IOptions<DemoHubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (await db.DemoSites.AnyAsync(cancellationToken))
        {
            return;
        }

        var cfg = options.Value;
        var now = timeProvider.GetUtcNow();
        var sites = new List<DemoSite>();

        if (!string.IsNullOrWhiteSpace(cfg.SeedShopSecret))
        {
            sites.Add(new DemoSite
            {
                Id = Guid.NewGuid(),
                Slug = "shop-a",
                Name = "A 購物網",
                Description = "模擬第三方電商前台（Explicit Consent，首次登入會詢問會員是否同意授權 Email 與個人資料）。",
                AccentColor = "#0f766e",
                ClientId = "demo-shop-a",
                ProtectedClientSecret = protector.Protect(cfg.SeedShopSecret),
                DefaultScopes = "openid profile email offline_access",
                IsSeeded = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        if (!string.IsNullOrWhiteSpace(cfg.SeedForumSecret))
        {
            sites.Add(new DemoSite
            {
                Id = Guid.NewGuid(),
                Slug = "forum-b",
                Name = "B 論壇",
                Description = "模擬第三方社群論壇（用來體驗跨站 Silent SSO：在 A 站登入後，點 B 站登入免輸帳密直接進入授權同意）。",
                AccentColor = "#1d4ed8",
                ClientId = "demo-forum-b",
                ProtectedClientSecret = protector.Protect(cfg.SeedForumSecret),
                DefaultScopes = "openid profile email offline_access",
                IsSeeded = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        if (sites.Count > 0)
        {
            db.DemoSites.AddRange(sites);
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
