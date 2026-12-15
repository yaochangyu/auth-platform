extern alias admin;
extern alias developer;
extern alias identity;

using admin::AdminApi.Infrastructure;
using developer::DeveloperApi.Infrastructure;
using identity::IdentityApi.Infrastructure.Persistence;
using identity::IdentityApi.OAuth;
using Microsoft.EntityFrameworkCore;
using Reqnroll;
using Testcontainers.PostgreSql;

namespace E2E.Tests.Support;

[Binding]
public static class TestRunHooks
{
    private static PostgreSqlContainer? _container;

    public static string ConnectionString { get; private set; } = string.Empty;

    // 四個 DbContext（identity、授權中心、developer、admin）各有自己的 Migration 歷程表，共用同一個資料庫。
    // 在整個測試回合開始時先全部套用，避免各情境平行啟動服務時同時 migrate。
    [BeforeTestRun]
    public static async Task StartContainerAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("e2e_test")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        await using var identityDb = new IdentityApiDbContext(
            new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options);
        await identityDb.Database.MigrateAsync();

        await using var oauthDb = new AuthServerDbContext(
            new DbContextOptionsBuilder<AuthServerDbContext>()
                .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention()
                .UseOpenIddict()
                .Options);
        await oauthDb.Database.MigrateAsync();

        await using var developerDb = new DeveloperApiDbContext(
            new DbContextOptionsBuilder<DeveloperApiDbContext>()
                .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention()
                .Options);
        await developerDb.Database.MigrateAsync();

        await using var adminDb = new AdminApiDbContext(
            new DbContextOptionsBuilder<AdminApiDbContext>()
                .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention()
                .Options);
        await adminDb.Database.MigrateAsync();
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
