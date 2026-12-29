using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DemoHub.Contracts;
using DemoHub.Infrastructure;
using DemoHub.Tests.Support;
using Microsoft.EntityFrameworkCore;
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
    private (HttpStatusCode Status, string Body)[] _concurrentResults = [];

    public void Dispose()
    {
        this._response?.Dispose();
        this._client?.Dispose();
        this._factory?.Dispose();
    }

    [Given("初始化 DemoHub 測試伺服器")]
    public void Given初始化DemoHub()
    {
        this._factory = new DemoHubWebApplicationFactory(TestRunHooks.ConnectionString);
        this._client = this._factory.CreateClient();
    }

    [When("同時送出 (\\d+) 筆相同代稱 \"([^\"]*)\" 的建立示範站台請求")]
    public async Task When同時送出建立請求(int count, string slug)
    {
        // 多跑幾輪提高碰撞機率? 先用單次 Barrier(count) 同步觸發，若兩個請求同時通過 AnyAsync 檢查就會在 SaveChangesAsync 撞唯一鍵。
        using var gate = new Barrier(count);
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
            gate.SignalAndWait(TimeSpan.FromSeconds(5));
            using var res = await this._client!.PostAsJsonAsync("/api/demo/sites", payload);
            var body = await res.Content.ReadAsStringAsync();
            return (res.StatusCode, body);
        }));

        this._concurrentResults = await Task.WhenAll(tasks);
    }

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
        this._response = target switch
        {
            "GET /api/demo/sites/non-existent-slug" => await this._client!.GetAsync("/api/demo/sites/non-existent-slug"),
            "POST /api/demo/sites (invalid)" => await this._client!.PostAsJsonAsync("/api/demo/sites", new CreateDemoSiteRequest("", "", "", null, "", "", null)),
            "POST /api/demo/sites/provision (unauth)" => await this._client!.PostAsJsonAsync("/api/demo/sites/provision", new ProvisionDemoSiteRequest("s1", "n1", "d1", "p1", null, null, null)),
            "POST /api/demo/sites/x/issue-secret (unauth)" => await this._client!.PostAsync("/api/demo/sites/x/issue-secret", null),
            "GET /sites/non-existent-slug/token" => await this._client!.GetAsync("/sites/non-existent-slug/token"),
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
}
