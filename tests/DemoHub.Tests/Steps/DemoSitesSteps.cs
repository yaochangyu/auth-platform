using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DemoHub.Contracts;
using DemoHub.Controllers;
using DemoHub.Infrastructure;
using DemoHub.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace DemoHub.Tests.Steps;

[Binding]
public sealed class DemoSitesSteps : IDisposable
{
    private DemoHubWebApplicationFactory? _factory;
    private HttpClient? _client;
    private HttpResponseMessage? _response;
    private string _responseBody = string.Empty;
    private string? _devSessionCookie;
    private InsertRendezvousInterceptor? _insertRendezvous;
    private (HttpStatusCode Status, string Body)[] _concurrentResults = [];

    public void Dispose()
    {
        this._insertRendezvous?.Dispose();
        this._response?.Dispose();
        this._client?.Dispose();
        this._factory?.Dispose();
    }

    [Given("初始化 DemoHub 測試伺服器")]
    public void Given初始化DemoHub()
    {
        this._factory = new DemoHubWebApplicationFactory(TestRunHooks.ConnectionString);
        this._insertRendezvous = new InsertRendezvousInterceptor(TimeSpan.FromSeconds(5));
        this._factory.DbInterceptors.Add(this._insertRendezvous);
    }

    [Given("已連結開發者帳號且 developer-api 可正常建立申請單")]
    public void Given已連結開發者帳號()
    {
        this._factory!.DeveloperApiHandler = new StubDeveloperApiHandler();
        var client = this.EnsureClient();
        using var scope = this._factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<OAuthFlowStore>();
        var session = store.SaveDevSession(new DevSessionState
        {
            SessionId = $"dev-{Guid.NewGuid():N}",
            AccessToken = "fake-dev-access-token",
            Email = "dev@example.com",
            Nickname = "Developer",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        });
        this._devSessionCookie = $"{DeveloperAuthController.DevCookieName}={session.SessionId}";
        _ = client;
    }

    [When("同時送出 (\\d+) 筆相同代稱 \"([^\"]*)\" 的建立示範站台請求")]
    public async Task When同時送出建立請求(int count, string slug)
    {
        var client = this.EnsureClient();
        await this.DeleteSiteAsync(slug);
        this._insertRendezvous!.Arm(count);
        var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            var payload = new CreateDemoSiteRequest(
                slug,
                $"Shop {i}",
                "Concurrent test",
                "#0f766e",
                $"client_{slug}_{i}",
                "secret-12345",
                ["openid"]);
            using var res = await client.PostAsJsonAsync("/api/demo/sites", payload);
            var body = await res.Content.ReadAsStringAsync();
            return (res.StatusCode, body);
        }));

        this._concurrentResults = await Task.WhenAll(tasks);
        this.AssertRendezvous();
    }

    [When("同時送出 (\\d+) 筆相同代稱 \"([^\"]*)\" 的一鍵申請示範站台請求")]
    public async Task When同時送出一鍵申請請求(int count, string slug)
    {
        var client = this.EnsureClient();
        await this.DeleteSiteAsync(slug);
        this._insertRendezvous!.Arm(count);
        var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            var payload = new ProvisionDemoSiteRequest(
                slug,
                $"Provisioned {i}",
                "Concurrent provision test",
                "Testing concurrent slug conflict",
                "Auth Platform",
                "#0f766e",
                ["openid"]);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/demo/sites/provision")
            {
                Content = JsonContent.Create(payload),
            };
            request.Headers.Add("Cookie", this._devSessionCookie);
            using var res = await client.SendAsync(request);
            var body = await res.Content.ReadAsStringAsync();
            return (res.StatusCode, body);
        }));

        this._concurrentResults = await Task.WhenAll(tasks);
        this.AssertRendezvous();
    }

    // 只有一筆 INSERT（實作以鎖序列化）時由回應與資料庫筆數判斷；兩筆以上 INSERT 卻沒會合，代表沒測到併發
    private void AssertRendezvous() => Assert.False(
        this._insertRendezvous!.TimedOut && this._insertRendezvous.InsertCount > 1,
        "demo_sites INSERT 會合逾時，併發情境沒有實際重疊");

    private async Task DeleteSiteAsync(string slug)
    {
        using var scope = this._factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemoHubDbContext>();
        await db.DemoSites.Where(s => s.Slug == slug).ExecuteDeleteAsync();
    }

    [Given("資料庫新增示範站台時回報唯一限制 \"([^\"]*)\" 衝突")]
    public void Given回報其他唯一限制衝突(string constraintName) =>
        this._factory!.DbInterceptors.Add(new UniqueViolationInterceptor(constraintName));

    [Then("應恰有 (\\d+) 筆回應 (\\d+) 與 (\\d+) 筆回應 (\\d+)")]
    public void Then併發結果應有一成功一衝突(int count1, int status1, int count2, int status2)
    {
        var actual1 = this._concurrentResults.Count(r => (int)r.Status == status1);
        var actual2 = this._concurrentResults.Count(r => (int)r.Status == status2);
        var summary = string.Join(", ", this._concurrentResults.Select(r => $"{(int)r.Status}: {r.Body}"));
        Assert.True(actual1 == count1 && actual2 == count2, $"預期 {count1}x{status1} + {count2}x{status2}，實際：{summary}");
    }

    [Then("(\\d+) 衝突回應的標題應為 \"([^\"]*)\" 且包含有效的 traceId")]
    public void Then衝突回應標題與TraceId(int status, string expectedTitle)
    {
        var conflict = this._concurrentResults.Single(r => (int)r.Status == status);
        using var doc = JsonDocument.Parse(conflict.Body);
        Assert.Equal(expectedTitle, doc.RootElement.GetProperty("title").GetString());
        Assert.True(
            doc.RootElement.TryGetProperty("traceId", out var traceIdProp) && !string.IsNullOrWhiteSpace(traceIdProp.GetString()),
            $"預期 409 回應包含非空 traceId，實際回應：{conflict.Body}");
    }

    [Then("資料庫中代稱 \"([^\"]*)\" 應只存在 (\\d+) 筆示範站台")]
    public async Task Then資料庫代稱筆數(string slug, int expectedCount)
    {
        using var scope = this._factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemoHubDbContext>();
        var count = await db.DemoSites.CountAsync(s => s.Slug == slug);
        Assert.Equal(expectedCount, count);
    }

    [When("呼叫 \"([^\"]*)\"")]
    public async Task When呼叫端點(string target)
    {
        var client = this.EnsureClient();
        this._response = target switch
        {
            "GET /api/demo/sites/non-existent-slug" => await client.GetAsync("/api/demo/sites/non-existent-slug"),
            "POST /api/demo/sites (valid)" => await client.PostAsJsonAsync("/api/demo/sites", new CreateDemoSiteRequest($"pk-{Guid.NewGuid():N}"[..20], "Shop", "Desc", "#0f766e", "client_pk", "secret-12345", ["openid"])),
            "POST /api/demo/sites (invalid)" => await client.PostAsJsonAsync("/api/demo/sites", new CreateDemoSiteRequest("", "", "", null, "", "", null)),
            "POST /api/demo/sites/provision (unauth)" => await client.PostAsJsonAsync("/api/demo/sites/provision", new ProvisionDemoSiteRequest("s1", "n1", "d1", "p1", null, null, null)),
            "POST /api/demo/sites/x/issue-secret (unauth)" => await client.PostAsync("/api/demo/sites/x/issue-secret", null),
            "GET /api/demo/sites/non-existent-slug/session" => await client.GetAsync("/api/demo/sites/non-existent-slug/session"),
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
        };
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Then("回應狀態碼應為 (\\d+)")]
    public void Then狀態碼應為(int expected)
    {
        Assert.Equal(expected, (int)this._response!.StatusCode);
    }

    [Then("回應的 Problem Details 應包含有效的 traceId")]
    public void ThenProblemDetails包含TraceId()
    {
        using var doc = JsonDocument.Parse(this._responseBody);
        Assert.True(
            doc.RootElement.TryGetProperty("traceId", out var traceIdProp) && !string.IsNullOrWhiteSpace(traceIdProp.GetString()),
            $"預期 ProblemDetails 包含非空 traceId，實際回應：{this._responseBody}");
    }

    private HttpClient EnsureClient() => this._client ??= this._factory!.CreateClient();

    private sealed class StubDeveloperApiHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonSerializer.Serialize(new
            {
                id = Guid.NewGuid(),
                clientId = $"app_prov_{Guid.NewGuid():N}"[..16],
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class InsertRendezvousInterceptor(TimeSpan timeout) : DbCommandInterceptor, IDisposable
    {
        private Barrier? _barrier;
        private int _insertCount;
        private int _armed;
        private volatile bool _timedOut;

        public bool TimedOut => this._timedOut;

        public int InsertCount => Volatile.Read(ref this._insertCount);

        public void Arm(int count)
        {
            this._barrier?.Dispose();
            this._barrier = new Barrier(count);
            Volatile.Write(ref this._insertCount, 0);
            Volatile.Write(ref this._armed, 1);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            this.TryRendezvous(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            this.TryRendezvous(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void TryRendezvous(DbCommand command)
        {
            if (Volatile.Read(ref this._armed) == 0)
            {
                return;
            }

            if (!command.CommandText.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase)
                || !command.CommandText.Contains("demo_sites", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Interlocked.Increment(ref this._insertCount);
            if (!this._barrier!.SignalAndWait(timeout))
            {
                this._timedOut = true;
            }
        }

        public void Dispose() => this._barrier?.Dispose();
    }

    private sealed class UniqueViolationInterceptor(string constraintName) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("INSERT INTO demo_sites", StringComparison.OrdinalIgnoreCase)
                ? throw new Npgsql.PostgresException("duplicate key", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.UniqueViolation, constraintName: constraintName)
                : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}
