using Microsoft.EntityFrameworkCore;

namespace AuthShared;

// identity-api（含原 auth-server，ADR 0013）與 developer-api 共用同一份 OpenIddict 資料表（ADR 0006 共用資料庫）。
// 資料表由 identity-api（apps/identity-api/OAuth/Migrations）的 migration 建立與維護，developer-api 只透過 OpenIddict 管理器讀寫，不做 migration。
public abstract class OpenIddictStoreDbContext(DbContextOptions options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.UseOpenIddict();

        // OpenIddict 寫死 PascalCase 表名，覆寫以符合專案 snake_case 慣例。
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            entity.SetTableName(entity.GetTableName()!.Replace("OpenIddict", "openiddict_").ToLowerInvariant());
        }
    }
}
