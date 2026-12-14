using MemberApi.Infrastructure.Persistence;
using MemberApi.OAuth;
using Microsoft.EntityFrameworkCore;
using Reqnroll;
using Testcontainers.PostgreSql;

namespace AuthServer.Tests.Support;

[Binding]
public static class TestRunHooks
{
    private static PostgreSqlContainer? _container;

    public static string ConnectionString { get; private set; } = string.Empty;

    [BeforeTestRun]
    public static async Task StartContainerAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("auth_server_test")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        // 兩個 Feature 類別平行啟動伺服器，先在此完成 migration，避免同時套用互相衝突。
        var options = new DbContextOptionsBuilder<AuthServerDbContext>()
            .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options;
        await using (var dbContext = new AuthServerDbContext(options))
        {
            await dbContext.Database.MigrateAsync();
        }

        // 併入會員中心後（ADR 0013）members、sessions 等表由 member-api 的 migration 建立，不再手建最小資料表。
        var memberOptions = new DbContextOptionsBuilder<MemberApiDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var memberDbContext = new MemberApiDbContext(memberOptions);
        await memberDbContext.Database.MigrateAsync();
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
