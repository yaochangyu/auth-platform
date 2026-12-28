extern alias admin;
extern alias developer;

using admin::AdminApi.Infrastructure;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Reqnroll;
using Testcontainers.PostgreSql;

namespace IdentityApi.Tests.Support;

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
            .WithDatabase("member_api_test")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();
        await MigrateAllAsync(ConnectionString);
    }

    public static async Task<string> CreateIsolatedDatabaseAsync(string databaseName)
    {
        await ExecuteAdminSqlAsync($"create database {databaseName}");
        var isolatedCs = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = databaseName }.ConnectionString;
        await MigrateAllAsync(isolatedCs);
        return isolatedCs;
    }

    public static async Task DropIsolatedDatabaseAsync(string databaseName, string? isolatedConnectionString)
    {
        if (!string.IsNullOrWhiteSpace(isolatedConnectionString))
        {
            await using var conn = new NpgsqlConnection(isolatedConnectionString);
            NpgsqlConnection.ClearPool(conn);
        }

        await ExecuteAdminSqlAsync($"drop database if exists {databaseName} with (force)");
    }

    private static async Task ExecuteAdminSqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task MigrateAllAsync(string connectionString)
    {
        var options = new DbContextOptionsBuilder<IdentityApiDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var dbContext = new IdentityApiDbContext(options);
        await dbContext.Database.MigrateAsync();

        // 授權伺服器已併入同一個服務（ADR 0013）：openiddict_* 資料表由真正的 migration 建立。
        // 在此先完成，避免各情境平行啟動伺服器時同時套用。
        var oauthOptions = new DbContextOptionsBuilder<AuthServerDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options;
        await using var oauthDbContext = new AuthServerDbContext(oauthOptions);
        await oauthDbContext.Database.MigrateAsync();

        // 密碼異動與稽核同一交易（#113）：共用資料庫也要有 admin-api 建立的 audit_logs。
        var adminOptions = new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var adminDbContext = new AdminApiDbContext(adminOptions);
        await adminDbContext.Database.MigrateAsync();

        // 停權連帶斷路（#124）：共用資料庫也要有 developer-api 建立的資料表。
        var developerOptions = new DbContextOptionsBuilder<DeveloperApiDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var developerDbContext = new DeveloperApiDbContext(developerOptions);
        await developerDbContext.Database.MigrateAsync();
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
