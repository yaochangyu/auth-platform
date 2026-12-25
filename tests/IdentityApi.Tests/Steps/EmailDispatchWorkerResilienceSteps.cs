using System.Data.Common;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class EmailDispatchWorkerResilienceSteps(PostgreSqlTestBase testBase)
{
    private readonly string _databaseName = $"email_resilience_{Guid.NewGuid():N}";
    private readonly OutboxFailureInterceptor _interceptor = new();
    private string? _connectionString;
    private IHostApplicationLifetime? _lifetime;

    [AfterScenario("email-dispatch-resilience")]
    public async Task 清除獨立資料庫()
    {
        if (this._connectionString is null)
        {
            return;
        }

        await testBase.StopAsync();
        await using (var conn = new NpgsqlConnection(this._connectionString))
        {
            NpgsqlConnection.ClearPool(conn);
        }

        await using var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await adminConn.OpenAsync();
        await using var cmd = adminConn.CreateCommand();
        cmd.CommandText = $"drop database if exists {this._databaseName} with (force)";
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且模擬資料庫對 Outbox 查詢暫時失敗 (\\d+) 次")]
    public async Task Given獨立資料庫與待派發信件及模擬失敗(string email, int failureCount)
    {
        await using (var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = $"create database {this._databaseName}";
            await cmd.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString)
        {
            Database = this._databaseName,
        };
        this._connectionString = builder.ConnectionString;

        var identityOptions = new DbContextOptionsBuilder<IdentityApiDbContext>()
            .UseNpgsql(this._connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using (var db = new IdentityApiDbContext(identityOptions))
        {
            await db.Database.MigrateAsync();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = email,
                Subject = "Resilience Test",
                Body = "Body",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var oauthOptions = new DbContextOptionsBuilder<AuthServerDbContext>()
            .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options;
        await using (var oauthDb = new AuthServerDbContext(oauthOptions))
        {
            await oauthDb.Database.MigrateAsync();
        }

        this._interceptor.Arm(failureCount);
        await testBase.StartAsync(factory => factory.DbInterceptors.Add(this._interceptor), this._connectionString);
        this._lifetime = testBase.Factory.Services.GetRequiredService<IHostApplicationLifetime>();
    }

    [When("EmailDispatchWorker 執行輪詢並遭遇資料庫例外")]
    public async Task WhenWorker執行輪詢並遭遇資料庫例外()
    {
        for (var i = 0; i < 100; i++)
        {
            if (this._interceptor.TriggeredCount > 0 || this._lifetime!.ApplicationStopping.IsCancellationRequested)
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(this._interceptor.TriggeredCount > 0, "預期 EmailDispatchWorker 應已執行查詢並觸發模擬的資料庫例外");
        // 讓背景工作例外處理或 Host 停機流程有時間完成。
        await Task.Delay(200);
    }

    [Then("identity-api 服務應維持運作且未觸發停機")]
    public void Then服務應維持運作且未觸發停機()
    {
        Assert.False(this._lifetime!.ApplicationStopping.IsCancellationRequested, "EmailDispatchWorker 遭遇資料庫例外不應觸發 StopHost");
    }

    [Then("呼叫 GET /health 應回應 (\\d+)")]
    public async Task Then呼叫Health應回應(int expectedStatusCode)
    {
        var response = await testBase.Client.GetAsync("/health");
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
    }

    [Then("服務日誌應記錄警告並於下個週期重試")]
    public void Then服務日誌應記錄警告並於下個週期重試()
    {
        Assert.Contains(
            testBase.Factory.Logs,
            log => log.Message.Contains("重試", StringComparison.Ordinal));
    }

    [When("資料庫恢復正常並推進至下一個寄信輪詢週期")]
    public async Task When資料庫恢復正常並推進至下一個寄信輪詢週期()
    {
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(6));
        for (var i = 0; i < 100; i++)
        {
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            if (await db.OutboxMessages.AnyAsync(m => m.ProcessedAt != null))
            {
                break;
            }

            await Task.Delay(50);
        }
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件應已完成派發")]
    public async Task ThenOutbox信件應已完成派發(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.NotNull(message.ProcessedAt);
    }

    private sealed class OutboxFailureInterceptor : DbCommandInterceptor
    {
        private int _remainingFailures;
        private int _triggeredCount;

        public int TriggeredCount => Volatile.Read(ref this._triggeredCount);

        public void Arm(int failures)
        {
            Volatile.Write(ref this._remainingFailures, failures);
            Volatile.Write(ref this._triggeredCount, 0);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("outbox_messages", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Decrement(ref this._remainingFailures) >= 0)
            {
                Interlocked.Increment(ref this._triggeredCount);
                throw new PostgresException("sorry, too many clients already", "FATAL", "FATAL", "53300");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
