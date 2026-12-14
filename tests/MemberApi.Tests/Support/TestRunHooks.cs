using MemberApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Reqnroll;
using Testcontainers.PostgreSql;

namespace MemberApi.Tests.Support;

[Binding]
public static class TestRunHooks
{
    private static PostgreSqlContainer? _container;

    public static string ConnectionString { get; private set; } = string.Empty;

    [BeforeTestRun]
    public static async Task StartContainerAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("member_api_test")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        var options = new DbContextOptionsBuilder<MemberApiDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var dbContext = new MemberApiDbContext(options);
        await dbContext.Database.MigrateAsync();

        // 比照 auth-server 實際結構的最小 OpenIddict 資料表（欄位名稱與型別一致），
        // 讓登出所有裝置的 OAuth 撤銷契約可以在 member-api 測試中被真實驗證；於整個 Test Run 開始時建立一次，避免並行建表競爭。
        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS openiddict_applications (
                id text PRIMARY KEY,
                client_id varchar(100),
                display_name text
            );
            CREATE TABLE IF NOT EXISTS openiddict_authorizations (
                id text PRIMARY KEY,
                application_id text,
                creation_date timestamptz,
                scopes text,
                subject varchar(400),
                status varchar(50),
                type varchar(50)
            );
            CREATE TABLE IF NOT EXISTS openiddict_tokens (
                id text PRIMARY KEY,
                authorization_id text,
                creation_date timestamptz,
                subject varchar(400),
                status varchar(50),
                type varchar(150)
            );
            """);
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
