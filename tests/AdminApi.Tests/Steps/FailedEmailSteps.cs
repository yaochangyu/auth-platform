extern alias identity;

using System.Text.Json;
using AdminApi.Tests.Support;
using identity::IdentityApi.Email;
using identity::IdentityApi.Entities;
using identity::IdentityApi.Infrastructure.Persistence;
using identity::IdentityApi.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Reqnroll;

namespace AdminApi.Tests.Steps;

[Binding]
public class FailedEmailSteps(AdminApiTestBase testBase)
{
    private const string Url = "/api/v1/admin/failed-emails";

    // 跨情境遞增（不重置）且在未來：後寫入的列必定最新，排在共用資料庫的第一頁。截到微秒以便比對 PostgreSQL 回傳值。
    private static DateTimeOffset _nextCreatedAt = new(
        DateTimeOffset.UtcNow.AddHours(1).Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

    private readonly Dictionary<string, string> _recipients = [];
    private readonly Dictionary<string, DateTimeOffset> _createdAt = [];
    private bool _sent;

    [Given("outbox 有下列信件")]
    public void Given信件(Table table)
    {
        using var dbContext = Db(TestRunHooks.ConnectionString);
        foreach (var row in table.Rows)
        {
            var email = $"{Guid.NewGuid():N}@failed.test";
            this._recipients[row["代號"]] = email;
            var createdAt = _nextCreatedAt = _nextCreatedAt.AddSeconds(1);
            this._createdAt[row["代號"]] = createdAt;
            dbContext.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = email,
                Subject = $"主旨-{row["代號"]}",
                Body = "body-secret",
                CreatedAt = createdAt,
                ProcessedAt = row["已寄出"] == "是" ? createdAt : null,
                AttemptCount = int.Parse(row["嘗試次數"]),
                RetryCount = int.Parse(row["失敗次數"]),
                MaxRetries = int.Parse(row["上限"]),
                ErrorMessage = row["錯誤訊息"] is { Length: > 0 } error ? error : null,
                LastAttemptAt = int.Parse(row["嘗試次數"]) > 0 ? createdAt : null,
            });
        }

        dbContext.SaveChanges();
    }

    [When("管理員 \"([^\"]*)\" 查詢寄送失敗清單")]
    public Task When查詢(string name) => testBase.SendAsync(HttpMethod.Get, $"{Url}?pageSize=100", testBase.AdminToken(name));

    [When("超級管理員 \"([^\"]*)\" 查詢寄送失敗清單")]
    public Task When超級管理員查詢(string name) => testBase.SendAsync(HttpMethod.Get, Url, testBase.AdminToken(name));

    [When("管理員 \"([^\"]*)\" 查詢寄送失敗清單第 (\\d+) 頁，每頁 (\\d+) 筆")]
    public Task When分頁查詢(string name, int page, int pageSize) =>
        testBase.SendAsync(HttpMethod.Get, $"{Url}?page={page}&pageSize={pageSize}", testBase.AdminToken(name));

    [When("^以 (未登入|一般會員) 查詢寄送失敗清單$")]
    public Task When非管理員查詢(string who) => testBase.SendAsync(
        HttpMethod.Get, Url, who == "未登入" ? null : TestJwtIssuer.Create(testBase.MemberId("Alice").ToString(), role: "member"));

    [Then("清單中 \"([^\"]*)\" 的狀態應為 \"([^\"]*)\"，嘗試次數 (\\d+)，上限 (\\d+)")]
    public void Then狀態(string code, string status, int attempts, int max)
    {
        var item = this.Item(code);
        Assert.Equal(status, item.GetProperty("status").GetString());
        Assert.Equal(attempts, item.GetProperty("attemptCount").GetInt32());
        Assert.Equal(max, item.GetProperty("maxRetries").GetInt32());
    }

    [Then("清單中 \"([^\"]*)\" 的主旨、建立時間與最後嘗試時間應與寫入的相同")]
    public void Then值(string code)
    {
        var item = this.Item(code);
        Assert.Equal($"主旨-{code}", item.GetProperty("subject").GetString());
        Assert.Equal(this._createdAt[code], item.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(this._createdAt[code], item.GetProperty("lastAttemptAt").GetDateTimeOffset());
    }

    [Then("寄送失敗清單第 (\\d+) 頁（每頁 (\\d+) 筆）應只有 \"([^\"]*)\"")]
    public void Then頁內容(int page, int pageSize, string code)
    {
        var item = Assert.Single(this.Items());
        Assert.Equal(this._recipients[code], item.GetProperty("toEmail").GetString());
        Assert.Equal(page, testBase.LastBody.GetProperty("page").GetInt32());
        Assert.Equal(pageSize, testBase.LastBody.GetProperty("pageSize").GetInt32());
        Assert.True(testBase.LastBody.GetProperty("total").GetInt32() >= 2);
    }

    [Then("寄送失敗清單應為空")]
    public void Then空清單() => Assert.Empty(this.Items());

    [Then("清單不應包含 \"([^\"]*)\"")]
    public void Then不包含(string code) =>
        Assert.DoesNotContain(this.Items(), item => item.GetProperty("toEmail").GetString() == this._recipients[code]);

    [Then("清單中 \"([^\"]*)\" 的欄位應只有 \"([^\"]*)\"")]
    public void Then欄位(string code, string fields) => Assert.Equal(
        fields.Split(',').Order(), this.Item(code).EnumerateObject().Select(property => property.Name).Order());

    [Then("回應內容不應包含 \"([^\"]*)\"")]
    public void Then不含字串(string text) => Assert.DoesNotContain(text, testBase.LastBody.GetRawText());

    [Then("清單中 \"([^\"]*)\" 應排在 \"([^\"]*)\" 之前")]
    public void Then排序(string first, string second)
    {
        var emails = this.Items().Select(item => item.GetProperty("toEmail").GetString()).ToList();
        Assert.Contains(this._recipients[first], emails);
        Assert.Contains(this._recipients[second], emails);
        Assert.True(emails.IndexOf(this._recipients[first]) < emails.IndexOf(this._recipients[second]));
    }

    // 把審核交易寫入的那一列搬到獨立資料庫，交給 identity-api 的 worker 派送，避免影響共用資料庫的其他情境。
    [When("審核通知信在郵件服務中斷 (\\d+) 小時期間派送")]
    public async Task When中斷期間派送(int hours)
    {
        var message = Assert.Single(testBase.OutboxMessages());
        var database = $"review_outage_{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = database }.ConnectionString;
        await ExecuteAsync($"create database {database}");
        try
        {
            var time = new PollSignalingTimeProvider(message.CreatedAt);
            await using (var dbContext = Db(connectionString))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.OutboxMessages.Add(message);
                await dbContext.SaveChangesAsync();
            }

            var recoverAt = time.GetUtcNow().AddHours(hours);
            var sender = new OutageSender(time, recoverAt);
            await using var services = new ServiceCollection()
                .AddDbContext<IdentityApiDbContext>(options => options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention())
                .AddSingleton<IEmailSender>(sender)
                .BuildServiceProvider();
            using var worker = new EmailDispatchWorker(
                services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<EmailDispatchWorker>.Instance);
            await worker.StartAsync(CancellationToken.None);
            while (!sender.Sent && time.GetUtcNow() < recoverAt.AddHours(2))
            {
                Assert.True(await time.WaitForPollAsync(), "等待 worker 輪詢逾時");
                time.Advance(TimeSpan.FromMinutes(1));
            }

            await worker.StopAsync(CancellationToken.None);
            this._sent = sender.Sent;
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

    [Then("審核通知信應在服務恢復後寄出")]
    public void Then寄出() => Assert.True(this._sent, "郵件服務恢復後 2 小時內仍未寄出（已放棄重試）");

    private List<JsonElement> Items()
    {
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        return [.. testBase.LastBody.GetProperty("items").EnumerateArray()];
    }

    private JsonElement Item(string code) =>
        Assert.Single(this.Items(), item => item.GetProperty("toEmail").GetString() == this._recipients[code]);

    private static IdentityApiDbContext Db(string connectionString) => new(
        new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(connectionString).UseSnakeCaseNamingConvention().Options);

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

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            this.Send();

        public Task SendAsync(string toEmail, string subject, string htmlBody, string? fromName, CancellationToken cancellationToken = default) =>
            this.Send();

        private Task Send()
        {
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
