extern alias identity;

using identity::IdentityApi.Infrastructure.Persistence;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Reqnroll;
using Testcontainers.PostgreSql;

namespace AdminApi.Tests.Support;

// 只建立 developer-api 與 auth-server 擁有的表（正式環境由它們的 migration 建立），不含 audit_logs。
public class OtherServicesSchemaContext(DbContextOptions<OtherServicesSchemaContext> options) : AdminApiDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Model.RemoveEntityType(typeof(AuditLog));
        // outbox_messages 由下面的 identity-api migration 建立，這裡先建會讓 migration 失敗。
        foreach (var outbox in modelBuilder.Model.GetEntityTypes().Where(entity => entity.GetTableName() == "outbox_messages").ToList())
        {
            modelBuilder.Model.RemoveEntityType(outbox);
        }

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            entity.SetIsTableExcludedFromMigrations(false);
        }
    }
}

[Binding]
public static class TestRunHooks
{
    private static PostgreSqlContainer? _container;

    public static string ConnectionString { get; private set; } = string.Empty;

    // 變異測試（scripts/mutation-test.sh）時，環境啟動失敗會讓每個情境都紅燈，被當成「已殺掉」；改為結束行程，讓它記為 Timeout。
    [BeforeTestRun]
    public static async Task StartAsync()
    {
        try
        {
            await StartContainerAsync();
        }
        catch (Exception ex) when (Environment.GetEnvironmentVariable("MUTATION_TESTING") == "1")
        {
            Console.Error.WriteLine(ex);
            Environment.Exit(1);
        }
    }

    private static async Task StartContainerAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("admin_api_test")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        var otherOptions = new DbContextOptionsBuilder<OtherServicesSchemaContext>()
            .UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().UseOpenIddict().Options;
        await using (var others = new OtherServicesSchemaContext(otherOptions))
        {
            await others.Database.EnsureCreatedAsync();
        }

        // EnsureCreated 之後才能跑：資料庫已有資料表時 EnsureCreated 不會做事。
        await using (var members = new IdentityApiDbContext(
            new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options))
        {
            await members.Database.MigrateAsync();
        }

        // 用真正的 migration 建立 audit_logs 與不可篡改觸發器，migration 本身也一併被測到。
        var options = new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention().UseOpenIddict().Options;
        await using var dbContext = new AdminApiDbContext(options);
        await dbContext.Database.MigrateAsync();
    }

    [AfterTestRun]
    public static async Task StopContainerAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
