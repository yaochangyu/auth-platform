using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IdentityApi.Tests.Support;

/// <summary>
/// 每個情境（Scenario）建立指向共用 PostgreSQL 容器（見 TestRunHooks）的 WebApplicationFactory。
/// 容器本身於整個 Test Run 只啟動一次，此類別只負責情境層級的測試伺服器生命週期。
/// </summary>
public class PostgreSqlTestBase
{
    private IdentityApiWebApplicationFactory? _factory;

    public HttpClient Client { get; private set; } = null!;

    public IdentityApiWebApplicationFactory Factory => this._factory!;

    public Microsoft.Extensions.Time.Testing.FakeTimeProvider TimeProvider => this._factory!.TimeProvider;

    public HttpResponseMessage? LastResponse { get; set; }

    // 最近一次忘記密碼請求的耗時（用戶端量測）。
    public TimeSpan LastElapsed { get; set; }

    public ProblemDetailsPayload? LastProblemDetails { get; set; }

    // 最近一批重複請求的結果（狀態碼、是否要求等待），供「每次回應…」使用。
    public List<(int Status, bool Wait)> Batch { get; } = [];

    public Task StartAsync(Action<IdentityApiWebApplicationFactory>? configure = null, string? connectionString = null)
    {
        this._factory = new IdentityApiWebApplicationFactory(connectionString ?? TestRunHooks.ConnectionString);
        configure?.Invoke(this._factory);

        // ponytail: Domain=.1111.com.tw 的 Cookie 在 localhost 測試主機下不符合瀏覽器同源規則，
        // 自動 CookieContainer 會靜默丟棄，改由 Steps 手動解析 Set-Cookie 標頭並帶入後續請求。
        this.Client = this._factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        return Task.CompletedTask;
    }

    public async Task<HttpResponseMessage> SendAndRecordAsync(HttpRequestMessage request, HttpClient? client = null)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var response = await (client ?? this.Client).SendAsync(request);
        this.LastElapsed = Stopwatch.GetElapsedTime(startedAt);
        await this.RecordAsync(response);
        return response;
    }

    public async Task RecordAsync(HttpResponseMessage response)
    {
        this.LastResponse = response;
        this.LastProblemDetails = null;

        var raw = await response.Content.ReadAsStringAsync();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                this.LastProblemDetails = System.Text.Json.JsonSerializer.Deserialize<ProblemDetailsPayload>(
                    raw,
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
                    {
                        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                    });
            }
            catch
            {
                // ignore
            }
        }
    }

    public async Task StopAsync()
    {
        this.Client?.Dispose();

        if (this._factory is not null)
        {
            await this._factory.DisposeAsync();
            this._factory = null;
        }
    }
}
