using IdentityApi.Email;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using IdentityApi.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class EmailRetryByCategorySteps(PostgreSqlTestBase testBase, IdentityEditSteps identity, ScenarioContext scenarioContext)
{
    private bool _sent;
    private List<DateTimeOffset> _attempts = [];
    private TimeSpan _step;
    private OutboxMessage? _result;

    // 把真實流程寫入的那一列搬到獨立資料庫，交給 worker 以假時間派送，避免影響共用資料庫的其他情境。
    [When("主旨 \"([^\"]*)\"、收件者為該會員的信件在郵件服務中斷 (\\d+) 小時期間派送")]
    public Task When該會員中斷期間派送(string subject, int hours) =>
        this.When中斷期間派送(subject, scenarioContext.Get<string>("email"), hours);

    // 資料庫由平行情境共用，主旨也會跨類別重複：一定要以收件者鎖定本情境的那一列。
    [When("主旨 \"([^\"]*)\"、收件者 \"([^\"]*)\" 的信件在郵件服務中斷 (\\d+) 小時期間派送")]
    public async Task When中斷期間派送(string subject, string recipient, int hours)
    {
        OutboxMessage message;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var source = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            // 部分步驟類別會為 Email 加情境後綴，兩種寫法都比對。
            var suffixed = identity.A(recipient);
            message = await source.OutboxMessages.AsNoTracking()
                .SingleAsync(row => row.Subject == subject && (row.ToEmail == recipient || row.ToEmail == suffixed));
        }

        var start = DateTimeOffset.UtcNow;
        message.CreatedAt = start;
        message.ProcessedAt = null;
        message.RetryCount = 0;
        message.AttemptCount = 0;
        message.ErrorMessage = null;
        message.LastAttemptAt = null;

        var database = $"email_retry_{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = database }.ConnectionString;
        await ExecuteAsync($"create database {database}");
        try
        {
            var time = new PollSignalingTimeProvider(start);
            var recoverAt = start.AddHours(hours);
            var sender = new OutageSender(time, recoverAt);
            await using var services = new ServiceCollection()
                .AddDbContext<IdentityApiDbContext>(options => options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention())
                .AddSingleton<IEmailSender>(sender)
                .BuildServiceProvider();
            using (var scope = services.CreateScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                await dbContext.Database.MigrateAsync();
                dbContext.OutboxMessages.Add(message);
                await dbContext.SaveChangesAsync();
            }

            using var worker = new EmailDispatchWorker(
                services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<EmailDispatchWorker>.Instance);
            await worker.StartAsync(CancellationToken.None);
            // 超長中斷以 5 分鐘為步距，避免輪詢次數過多。
            var step = this._step = TimeSpan.FromMinutes(hours > 24 ? 5 : 1);
            while (!sender.Sent && time.GetUtcNow() < recoverAt.AddHours(2))
            {
                Assert.True(await time.WaitForPollAsync(), "等待 worker 輪詢逾時");
                time.Advance(step);
            }

            await worker.StopAsync(CancellationToken.None);
            this._sent = sender.Sent;
            this._attempts = sender.Attempts;
            using var resultScope = services.CreateScope();
            this._result = await resultScope.ServiceProvider.GetRequiredService<IdentityApiDbContext>()
                .OutboxMessages.AsNoTracking().SingleAsync();
        }
        finally
        {
            await using (var pooled = new NpgsqlConnection(connectionString))
            {
                NpgsqlConnection.ClearPool(pooled);
            }

            await ExecuteAsync($"drop database {database} with (force)");
        }
    }

    [Then("該信件應在服務恢復後寄出")]
    public void Then寄出()
    {
        Assert.True(this._sent, $"郵件服務恢復後 2 小時內仍未寄出（嘗試 {this._attempts.Count} 次後放棄）");
        Assert.NotNull(this._result!.ProcessedAt);
    }

    [Then("該信件應放棄寄送，總嘗試次數超過 (\\d+) 次")]
    public void Then放棄(int minimum)
    {
        Assert.False(this._sent, "中斷 72 小時後不應再寄出");
        Assert.True(this._attempts.Count > minimum, $"總嘗試次數只有 {this._attempts.Count}");
        // 使用者定案：合計約 24 小時、單次間隔上限 1 小時（容許一個輪詢步距的誤差）。
        Assert.InRange(this._attempts[^1] - this._attempts[0], TimeSpan.FromHours(23), TimeSpan.FromHours(25));
        Assert.All(this._attempts.Zip(this._attempts.Skip(1)), pair =>
            Assert.True(pair.Second - pair.First <= TimeSpan.FromHours(1) + this._step, $"間隔過長：{pair.Second - pair.First}"));
        // 終態：已放棄（與清單契約的 Exhausted 一致），不是只把退避拉得很長。
        Assert.Null(this._result!.ProcessedAt);
        Assert.True(this._result.AttemptCount >= this._result.MaxRetries, $"尚未放棄：{this._result.AttemptCount}/{this._result.MaxRetries}");
    }

    [Then("該信件應只嘗試 (\\d+) 次即放棄")]
    public void Then只嘗試(int attempts)
    {
        Assert.False(this._sent);
        Assert.Equal(attempts, this._attempts.Count);
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class OutageSender(TimeProvider time, DateTimeOffset recoverAt) : IEmailSender
    {
        public volatile bool Sent;
        public List<DateTimeOffset> Attempts { get; } = [];

        public Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
        {
            this.Attempts.Add(time.GetUtcNow());
            if (time.GetUtcNow() < recoverAt)
            {
                return Task.FromException(new IOException("SMTP 中斷"));
            }

            this.Sent = true;
            return Task.CompletedTask;
        }
    }

    // worker 每輪詢完一次就建立等待計時器，藉此得知可以再推進時間。
    private sealed class PollSignalingTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly SemaphoreSlim _polled = new(0);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            this._polled.Release();
            return timer;
        }

        public Task<bool> WaitForPollAsync() => this._polled.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
