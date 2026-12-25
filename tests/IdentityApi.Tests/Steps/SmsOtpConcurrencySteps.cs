using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Sms;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class SmsOtpConcurrencySteps
{
    private const int Parallelism = 20;
    private readonly GateSmsSender _sender = new();
    private readonly string _databaseName = $"sms_concurrency_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;
    private IdentityApiWebApplicationFactory? _root;
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string? _cookie;
    private HttpResponseMessage[] _responses = [];
    private TimeSpan _parallelElapsed;
    private Task<HttpResponseMessage>? _first;
    private HttpResponseMessage? _second;
    private HttpResponseMessage? _single;
    private NpgsqlConnection? _lockConnection;
    private NpgsqlTransaction? _lockTransaction;

    private static string Phone(int i) => $"09{i:D8}";

    private static string Ip(int i) => $"198.51.100.{i + 1}";

    [Given("^並行簡訊情境的測試伺服器$")]
    public Task Given伺服器() => this.StartAsync();

    [Given("^並行簡訊情境的測試伺服器，每會員每日上限為 (\\d+)$")]
    public Task Given會員上限(int limit) => this.StartAsync(f => f.SmsDailyLimitPerMember = limit);

    [Given("^並行簡訊情境的測試伺服器，全站每日上限為 (\\d+)$")]
    public Task Given全站上限(int limit) => this.StartAsync(f => f.SmsGlobalDailyLimit = limit);

    [Given("^並行簡訊情境的測試伺服器，每個來源 IP 每日上限為 (\\d+)$")]
    public Task GivenIp上限(int limit) => this.StartAsync(f => f.SmsDailyLimitPerIp = limit);

    private async Task StartAsync(Action<IdentityApiWebApplicationFactory>? configure = null)
    {
        await using (var admin = new NpgsqlConnection(TestRunHooks.ConnectionString))
        {
            await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"create database {this._databaseName}", admin);
            await command.ExecuteNonQueryAsync();
        }

        this._connectionString = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._databaseName }.ConnectionString;
        await using (var db = this.Db())
        {
            await db.Database.MigrateAsync();
        }

        this._root = new IdentityApiWebApplicationFactory(this._connectionString);
        // 放寬「每 IP＋路徑每分鐘」的記憶體限流，才驗得到資料庫額度本身。
        this._root.Settings["RateLimiting:PermitLimit"] = "1000";
        this._root.Settings["Sms:LockWaitTimeoutSeconds"] = "20";
        configure?.Invoke(this._root);
        this._factory = this._root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISmsSender>();
            services.AddSingleton<ISmsSender>(this._sender);
            services.ConfigureDbContext<IdentityApiDbContext>(options => options.AddInterceptors(new SlowSmsOtpReads()));
        }));
        this._client = this._factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    private IdentityApiDbContext Db() => new(new DbContextOptionsBuilder<IdentityApiDbContext>()
        .UseNpgsql(this._connectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private async Task<HttpResponseMessage> SendAsync(string phone, string ip)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/send-sms-otp")
        {
            Content = JsonContent.Create(new { phoneNumber = phone, purpose = "PhoneVerification" }),
        };
        request.Headers.Add("X-Forwarded-For", ip);
        if (this._cookie is not null)
        {
            request.Headers.Add("Cookie", this._cookie);
        }

        return await this._client!.SendAsync(request);
    }

    private async Task SendParallelAsync(Func<int, string> phone, Func<int, string> ip)
    {
        var sw = Stopwatch.StartNew();
        this._responses = await Task.WhenAll(Enumerable.Range(0, Parallelism).Select(i => Task.Run(() => this.SendAsync(phone(i), ip(i)))));
        this._parallelElapsed = sw.Elapsed;
    }

    [Given("^並行簡訊情境有一位已登入的會員$")]
    public async Task Given已登入會員()
    {
        const string email = "sms-concurrency@example.com";
        const string password = "P@ssw0rd2026!";
        await MemberSeeder.SeedMemberAsync(this._root!, email, MemberStatus.Active, password);
        using var login = await this._client!.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        this._cookie = login.Headers.GetValues("Set-Cookie").First(header => header.StartsWith(".AspNetCore.Cookies=")).Split(';')[0];
    }

    [When("^20 個不同來源 IP 同時對同一支手機發送簡訊$")]
    public Task When同一手機() => this.SendParallelAsync(_ => Phone(0), Ip);

    [When("^這位會員同時對 20 支不同手機發送簡訊，來源 IP 各不相同$")]
    public Task When會員並行() => this.SendParallelAsync(Phone, Ip);

    [When("^20 個不同來源 IP 同時對 20 支不同手機發送簡訊$")]
    public Task When全站並行() => this.SendParallelAsync(Phone, Ip);

    [When("^同一個來源 IP 同時對 20 支不同手機發送簡訊$")]
    public Task When同一Ip() => this.SendParallelAsync(Phone, _ => Ip(0));

    [Then("^並行結果應為 (\\d+) 次 200、(\\d+) 次 (\\d+)$")]
    public void Then結果(int succeeded, int rejected, int rejectedStatus)
    {
        var actual = string.Join(", ", this._responses.GroupBy(r => (int)r.StatusCode).OrderBy(g => g.Key).Select(g => $"{g.Key}×{g.Count()}"));
        var expected = $"200×{succeeded}, {rejectedStatus}×{rejected}";
        Assert.Equal(expected, actual);
    }

    [Then("^每個被拒絕的回應都帶有 Retry-After$")]
    public void ThenRetryAfter() => Assert.All(
        this._responses.Where(r => !r.IsSuccessStatusCode),
        r => Assert.True(int.Parse(r.Headers.GetValues("Retry-After").Single()) > 0));

    [Then("^資料庫應只有 (\\d+) 筆簡訊紀錄$")]
    public async Task Then筆數(int expected)
    {
        await using var db = this.Db();
        Assert.Equal(expected, await db.SmsOtps.CountAsync());
    }

    [Then("^簡訊供應商應只被呼叫 (\\d+) 次$")]
    public void Then呼叫次數(int expected) => Assert.Equal(expected, this._sender.Calls);

    [Given("^簡訊供應商對第一則簡訊遲遲不回應$")]
    public void Given供應商卡住() => this._sender.BlockFirst = true;

    [When("^第一支手機發送簡訊且卡在供應商呼叫$")]
    public async Task When第一支()
    {
        this._first = this.SendAsync(Phone(0), Ip(0));
        await this._sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [When("^第二支手機發送簡訊$")]
    public async Task When第二支() => this._second = await this.SendAsync(Phone(1), Ip(1)).WaitAsync(TimeSpan.FromSeconds(10));

    [Then("^第二支手機應在 10 秒內收到 200$")]
    public void Then第二支() => Assert.Equal(HttpStatusCode.OK, this._second!.StatusCode);

    [When("^簡訊供應商回應第一則簡訊$")]
    public void When供應商回應() => this._sender.Release.TrySetResult();

    [Then("^第一支手機應收到 200$")]
    public async Task Then第一支() => Assert.Equal(HttpStatusCode.OK, (await this._first!.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);

    [Given("^並行簡訊情境的測試伺服器，等鎖逾時使用預設值$")]
    public Task Given預設() => this.StartAsync(f => f.Settings.Remove("Sms:LockWaitTimeoutSeconds"));

    [Given("^並行簡訊情境的測試伺服器，等鎖逾時使用預設值且同時進入上限為 (\\d+)$")]
    public Task Given上限(int n) => this.StartAsync(f => { f.Settings.Remove("Sms:LockWaitTimeoutSeconds"); f.Settings["Sms:MaxConcurrentLockWaiters"] = n.ToString(); });

    private Task? _parallel;

    [When("^20 個不同來源 IP 開始對 20 支不同手機發送簡訊$")]
    public void When開始() => this._parallel = this.SendParallelAsync(Phone, Ip);

    [Then("^等鎖期間資料庫等鎖連線最多恰為 (\\d+) 條且健康檢查為 200$")]
    public async Task Then等鎖(int n)
    {
        await using var c = new NpgsqlConnection(this._connectionString);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand("select count(*) from pg_locks where locktype = 'advisory' and not granted and database = (select oid from pg_database where datname = current_database())", c);
        long max = 0;
        var health = false;
        while (!this._parallel!.IsCompleted)
        {
            max = Math.Max(max, (long)(await cmd.ExecuteScalarAsync())!);
            if (!health && max >= n) { await this.Then健康檢查(); Assert.False(this._parallel.IsCompleted); health = true; }
            await Task.Delay(50);
        }
        await this._parallel;
        Assert.Equal(n, max);
        Assert.True(health);
    }

    [Given("^測試端已占住簡訊全站鎖$")]
    public async Task Given占住全站鎖()
    {
        this._lockConnection = new NpgsqlConnection(this._connectionString);
        await this._lockConnection.OpenAsync();
        this._lockTransaction = await this._lockConnection.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand("select pg_advisory_xact_lock(hashtext('sms-otp-quota'))", this._lockConnection, this._lockTransaction);
        await cmd.ExecuteNonQueryAsync();
    }

    [Then("^並行結果應全部為 503 且錯誤類型為 \"([^\"]+)\"$")]
    public async Task Then全部503(string expectedType)
    {
        Assert.Equal(Parallelism, this._responses.Length);
        foreach (var response in this._responses)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(expectedType, body.GetProperty("type").GetString());
        }
    }

    [Then("^被拒絕的錯誤類型應全部為 \"([^\"]+)\"$")]
    public async Task Then型別(string t)
    {
        foreach (var r in this._responses.Where(r => !r.IsSuccessStatusCode))
            Assert.Equal(t, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [Then("^每個被拒絕的回應都帶有 Retry-After 為 (\\d+)$")]
    public void ThenRetryAfter為(int expectedSeconds) => Assert.All(
        this._responses.Where(r => !r.IsSuccessStatusCode),
        r => Assert.Equal(expectedSeconds, int.Parse(r.Headers.GetValues("Retry-After").Single())));

    [Then("^並行請求應在 (\\d+) 秒內全數完成$")]
    public void Then耗時(int maxSeconds) =>
        Assert.True(this._parallelElapsed < TimeSpan.FromSeconds(maxSeconds), $"實際耗時 {this._parallelElapsed.TotalSeconds:F2} 秒，超過 {maxSeconds} 秒");

    [Then("^健康檢查端點應回傳 200$")]
    public async Task Then健康檢查()
    {
        using var response = await this._client!.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [When("^測試端釋放簡訊全站鎖$")]
    public async Task When釋放全站鎖()
    {
        if (this._lockTransaction is not null)
        {
            await this._lockTransaction.RollbackAsync();
            await this._lockTransaction.DisposeAsync();
            this._lockTransaction = null;
        }

        if (this._lockConnection is not null)
        {
            await this._lockConnection.DisposeAsync();
            this._lockConnection = null;
        }
    }

    [When("^單一手機發送簡訊$")]
    public async Task When單一手機() => this._single = await this.SendAsync(Phone(0), Ip(0));

    [Then("^該次簡訊發送應收到 200$")]
    public void Then單一手機() => Assert.Equal(HttpStatusCode.OK, this._single!.StatusCode);

    [AfterScenario]
    public async Task Cleanup()
    {
        await this.When釋放全站鎖();
        this._sender.Release.TrySetResult();
        this._client?.Dispose();
        if (this._factory is not null)
        {
            await this._factory.DisposeAsync();
        }

        this._root?.Dispose();

        // 每個情境有自己的資料庫與連線池，不清掉會一直累積到超過 PostgreSQL 連線上限。
        if (this._connectionString.Length > 0)
        {
            await using var connection = new NpgsqlConnection(this._connectionString);
            NpgsqlConnection.ClearPool(connection);
        }
    }

    // 放大「查完額度、尚未寫入」的空窗，讓競態每次都重現，而不是靠運氣。
    private sealed class SlowSmsOtpReads : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM sms_otps", StringComparison.Ordinal))
            {
                await Task.Delay(50, cancellationToken);
            }

            return result;
        }
    }

    private sealed class GateSmsSender : ISmsSender
    {
        private int _calls;

        public int Calls => this._calls;

        public bool BlockFirst { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref this._calls) == 1 && this.BlockFirst)
            {
                this.Entered.TrySetResult();
                await this.Release.Task.WaitAsync(cancellationToken);
            }
        }
    }
}
