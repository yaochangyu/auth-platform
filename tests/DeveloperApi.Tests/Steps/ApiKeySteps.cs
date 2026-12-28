using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthShared;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ApiKeySteps(DeveloperApiTestBase testBase) : IAsyncDisposable
{
    private const string EchoPath = "/api/v1/m2m/echo";
    private const string Body = "{\"orderId\":42}";

    private readonly List<(Guid Id, string ApiKey, string ApiSecret)> _keys = [];
    private string _lastKey = string.Empty;
    private string _lastSecret = string.Empty;
    private NpgsqlConnection? _lockConn;
    private NpgsqlTransaction? _lockTx;
    private int _lockBackendPid;
    private Task<HttpResponseMessage>? _pendingCreate;
    private bool _rowLockDenied;
    private readonly List<DirectoryInfo> _tempDirectories = [];

    [Given("測試伺服器改以暫存金鑰目錄重新啟動")]
    public Task Given暫存金鑰目錄()
    {
        this._tempDirectories.Add(Directory.CreateTempSubdirectory("dp-"));
        return testBase.RestartWithAsync("Auth:DataProtectionKeyDirectory", this._tempDirectories[0].FullName);
    }

    // Data Protection 未固定 Application Name 時以部署目錄區分，換目錄就解不開既有的 API Secret。
    [Given("測試伺服器以同一個金鑰目錄、另一個部署目錄重新啟動")]
    public async Task Given另一個部署目錄()
    {
        this._tempDirectories.Add(Directory.CreateTempSubdirectory("content-"));
        await testBase.StopAsync();
        testBase.Start(factory =>
        {
            factory.Settings["Auth:DataProtectionKeyDirectory"] = this._tempDirectories[0].FullName;
            factory.Settings["contentRoot"] = this._tempDirectories[1].FullName;
        });
    }

    [AfterScenario]
    public void DeleteTempDirectories() => this._tempDirectories.ForEach(directory => directory.Delete(true));

    [When("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 建立 API Key，名稱 \"([^\"]*)\"、環境 \"([^\"]*)\"、範疇 \"([^\"]*)\"、到期 \"([^\"]*)\"")]
    public async Task When建立(string developer, string project, string name, string environment, string scopes, string expiry)
    {
        await testBase.SendAsync(HttpMethod.Post, this.Url(project), testBase.TokenFor(developer), new
        {
            name,
            environment,
            scopes = scopes.Length == 0 ? [] : scopes.Split('、'),
            expiresAt = this.ExpiryFromNow(expiry),
        });

        if (testBase.LastResponse!.IsSuccessStatusCode)
        {
            this._lastKey = testBase.LastBody.GetProperty("apiKey").GetString()!;
            this._lastSecret = testBase.LastBody.GetProperty("apiSecret").GetString()!;
            this._keys.Add((testBase.LastBody.GetProperty("id").GetGuid(), this._lastKey, this._lastSecret));
        }
    }

    [Given("開發者 \"([^\"]*)\" 已為專案 \"([^\"]*)\" 建立 API Key，範疇 \"([^\"]*)\"，到期 \"([^\"]*)\"")]
    public async Task Given已建立(string developer, string project, string scopes, string expiry)
    {
        await this.When建立(developer, project, "整合測試", "Live", scopes, expiry);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
    }

    [When("開發者 \"([^\"]*)\" 取得專案 \"([^\"]*)\" 的 API Key 清單")]
    public Task When列出(string developer, string project) =>
        testBase.SendAsync(HttpMethod.Get, this.Url(project), testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 撤銷專案 \"([^\"]*)\" 的第 (\\d+) 把 API Key")]
    public Task When撤銷(string developer, string project, int index) =>
        testBase.SendAsync(HttpMethod.Delete, $"{this.Url(project)}/{this._keys[index - 1].Id}", testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 嘗試對專案 \"([^\"]*)\" 的 API Key (建立金鑰|列出清單|撤銷金鑰)")]
    public Task When對他人專案執行(string developer, string project, string action) => action switch
    {
        "建立金鑰" => this.When建立(developer, project, "入侵", "Live", "profile", ""),
        "列出清單" => this.When列出(developer, project),
        _ => testBase.SendAsync(HttpMethod.Delete, $"{this.Url(project)}/{Guid.NewGuid()}", testBase.TokenFor(developer)),
    };

    [When("以第 (\\d+) 把 API Key 簽章呼叫 M2M 連線檢查端點")]
    public Task When簽章呼叫(int index) => this.SendSignedAsync(this._keys[index - 1].ApiKey, this._keys[index - 1].ApiSecret);

    [When("以第 (\\d+) 把 API Key 簽章呼叫 M2M 連線檢查端點，時間戳記為 (\\d+) 分鐘前")]
    public Task When簽章呼叫舊時間戳記(int index, int minutesAgo) =>
        this.SendSignedAsync(this._keys[index - 1].ApiKey, this._keys[index - 1].ApiSecret, timestampOffset: TimeSpan.FromMinutes(-minutesAgo));

    [When("以 (.*) 呼叫 M2M 連線檢查端點")]
    public Task When以指定情況呼叫(string scenario) => scenario switch
    {
        "簽章後被篡改 Body 的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, sendBody: "{\"orderId\":9999}"),
        "簽章後被更動查詢字串的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, signedQuery: "?amount=1", sentQuery: "?amount=1000000"),
        "時間戳記為 6 分鐘前的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, timestampOffset: TimeSpan.FromMinutes(-6)),
        "時間戳記為 6 分鐘後的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, timestampOffset: TimeSpan.FromMinutes(6)),
        "以錯誤的 API Secret 簽章的請求" => this.SendSignedAsync(this._lastKey, "as_wrong-secret"),
        "使用不存在的 API Key 的請求" => this.SendSignedAsync("ak_live_does-not-exist", this._lastSecret),
        "缺少簽章標頭的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, omitSignature: true),
        "簽章格式不是 16 進位的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, forcedSignature: "not-hex-zzzz"),
        "簽章後 Body 超過 1 MB 的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, sendBody: new string('x', 1024 * 1024 + 1), signedBody: new string('x', 1024 * 1024 + 1)),
        "時間戳記為極端數值的請求" => this.SendSignedAsync(this._lastKey, this._lastSecret, forcedTimestamp: long.MaxValue.ToString()),
        "API Secret 無法解密的 API Key 請求" => this.CorruptSecretThenSendAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "未知的情況"),
    };

    [Then("回應的 API Key 應以 \"([^\"]*)\" 開頭")]
    public void ThenApiKey前綴(string prefix) => Assert.StartsWith(prefix, testBase.LastBody.GetProperty("apiKey").GetString());

    [Then("回應的 API Secret 應以 \"([^\"]*)\" 開頭")]
    public void ThenApiSecret前綴(string prefix) => Assert.StartsWith(prefix, testBase.LastBody.GetProperty("apiSecret").GetString());

    [Then("資料庫中的 API Key 只存 SHA-256 雜湊而不含 API Key 與 API Secret 明文")]
    public async Task Then只存雜湊()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = this._keys[^1].Id;
        var row = await dbContext.ApiKeys.AsNoTracking().SingleAsync(key => key.Id == id);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(this._lastKey))), row.KeyHash);

        // 整列資料序列化後都不得出現明文（API Secret 以 Data Protection 加密保存）。
        var stored = JsonSerializer.Serialize(row);
        Assert.DoesNotContain(this._lastKey, stored);
        Assert.DoesNotContain(this._lastSecret, stored);
    }

    [Then("API Key 清單應有 (\\d+) 把，且只顯示前綴而不含金鑰與密鑰明文")]
    public void Then清單(int count)
    {
        Assert.Equal(count, testBase.LastBody.GetProperty("items").GetArrayLength());
        Assert.Equal(this._lastKey[..16], testBase.LastBody.GetProperty("items")[0].GetProperty("prefix").GetString());
        Assert.DoesNotContain(this._lastKey, testBase.LastBodyText);
        Assert.DoesNotContain(this._lastSecret, testBase.LastBodyText);
    }

    [Given("專案 \"([^\"]*)\" 已被停用")]
    public async Task Given專案已停用(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[project];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(app => app.Status, ApplicationStatus.Suspended));
    }

    [Given("測試連線先鎖住專案 \"([^\"]*)\" 並改為停用（尚未提交）")]
    public async Task Given鎖住專案並改為停用未提交(string project)
    {
        await this.OpenLockTransactionAsync();

        var appId = testBase.ApplicationIds[project];
        await using var cmd = new NpgsqlCommand(
            "update developer_applications set status = @status where id = @id",
            this._lockConn,
            this._lockTx);
        cmd.Parameters.AddWithValue("status", (int)ApplicationStatus.Suspended);
        cmd.Parameters.AddWithValue("id", appId);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("開發者 \"([^\"]*)\" 非同步送出為專案 \"([^\"]*)\" 建立 API Key，名稱 \"([^\"]*)\"、環境 \"([^\"]*)\"、範疇 \"([^\"]*)\"、到期 \"([^\"]*)\"")]
    public void When非同步建立(string developer, string project, string name, string environment, string scopes, string expiry)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, this.Url(project))
        {
            Content = JsonContent.Create(new
            {
                name,
                environment,
                scopes = scopes.Length == 0 ? [] : scopes.Split('、'),
                expiresAt = this.ExpiryFromNow(expiry),
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", testBase.TokenFor(developer));
        this._pendingCreate = testBase.Client.SendAsync(request);
    }

    [When("等到建立 API Key 請求進入等待應用列鎖後提交測試交易")]
    public async Task When等待鎖後提交()
    {
        await using var probeConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probeConn.OpenAsync();

        var lockWaited = await this.WaitUntilBlockedAsync(probeConn);
        await this.CommitAndCapturePendingCreateAsync();

        Assert.True(lockWaited, "建立 API Key 請求未等待應用列鎖即完成。");
    }

    [Then("資料庫中專案 \"([^\"]*)\" 應有 (\\d+) 把 API Key")]
    public async Task Then資料庫ApiKey數量(string project, int expectedCount)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[project];
        var count = await dbContext.ApiKeys.AsNoTracking().CountAsync(key => key.ApplicationId == id);
        Assert.Equal(expectedCount, count);
    }

    [Given("測試連線先擋住 API Key 寫入")]
    public async Task Given擋住寫入()
    {
        await this.OpenLockTransactionAsync();
        await using var cmd = new NpgsqlCommand("lock table developer_api_keys in share mode", this._lockConn, this._lockTx);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("等到建立 API Key 請求卡在寫入時，嘗試鎖定專案 \"([^\"]*)\" 後放行寫入")]
    public async Task When嘗試鎖定(string project)
    {
        await using var probe = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probe.OpenAsync();

        var waited = await this.WaitUntilBlockedAsync(probe);
        try
        {
            await using var cmd = new NpgsqlCommand("select 1 from developer_applications where id = @id for update nowait", probe);
            cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project]);
            await cmd.ExecuteScalarAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            this._rowLockDenied = true;
        }

        await this.CommitAndCapturePendingCreateAsync();
        Assert.True(waited, "建立請求未卡在寫入");
    }

    [Then("停用當時應無法取得應用列鎖")]
    public void Then無法取得鎖() => Assert.True(this._rowLockDenied, "建立期間應用列未被鎖住");

    private async Task OpenLockTransactionAsync()
    {
        this._lockConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await this._lockConn.OpenAsync();
        this._lockBackendPid = this._lockConn.ProcessID;
        this._lockTx = await this._lockConn.BeginTransactionAsync();
    }

    private async Task<bool> WaitUntilBlockedAsync(NpgsqlConnection probe)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !this._pendingCreate!.IsCompleted)
        {
            await using var cmd = new NpgsqlCommand(
                "select exists(select 1 from pg_stat_activity where @lockPid = any(pg_blocking_pids(pid)))",
                probe);
            cmd.Parameters.AddWithValue("lockPid", this._lockBackendPid);
            if ((bool)(await cmd.ExecuteScalarAsync())!)
            {
                return true;
            }

            await Task.Delay(25);
        }

        return false;
    }

    private async Task CommitAndCapturePendingCreateAsync()
    {
        await this._lockTx!.CommitAsync();
        await this._lockTx.DisposeAsync();
        this._lockTx = null;

        var response = await this._pendingCreate!;
        testBase.LastResponse = response;
        testBase.SetLastBody(await response.Content.ReadAsStringAsync());
    }

    public async ValueTask DisposeAsync()
    {
        if (this._lockTx is not null)
        {
            await this._lockTx.DisposeAsync();
        }

        if (this._lockConn is not null)
        {
            await this._lockConn.DisposeAsync();
        }
    }

    [Then("M2M 回應的 clientId 應為專案 \"([^\"]*)\" 的 ClientId")]
    public void ThenM2mClientId(string project) =>
        Assert.Equal(testBase.ClientIds[project], testBase.LastBody.GetProperty("clientId").GetString());

    [Then("M2M 回應的範疇應為 \"([^\"]*)\"")]
    public void ThenM2m範疇(string scopes) =>
        Assert.Equal(scopes.Split('、').Order(), testBase.LastBody.GetProperty("scopes").EnumerateArray().Select(item => item.GetString()!).Order());

    private string Url(string project) => $"/api/v1/applications/{testBase.ApplicationIds[project]}/api-keys";

    private DateTimeOffset? ExpiryFromNow(string expiry)
    {
        if (expiry.Length == 0)
        {
            return null;
        }

        return testBase.Factory.TimeProvider.GetUtcNow().AddDays(int.Parse(expiry.Split(' ')[0]));
    }

    // 獨立於 AuthShared 之外，依 OpenAPI 文件描述的格式自行計算簽章：
    // METHOD \n PATH_AND_QUERY \n TIMESTAMP \n SHA256_HEX(BODY)，再以 API Secret 做 HMAC-SHA256（小寫 16 進位）。
    private static string Sign(string secret, string method, string pathAndQuery, long timestamp, string body)
    {
        var canonical = $"{method}\n{pathAndQuery}\n{timestamp}\n{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant()}";
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    // 模擬 Data Protection 金鑰環遺失：把密文改成無法解密的內容。
    private async Task CorruptSecretThenSendAsync()
    {
        await using (var scope = testBase.Factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
            var id = this._keys[^1].Id;
            await dbContext.ApiKeys.Where(key => key.Id == id).ExecuteUpdateAsync(setters => setters.SetProperty(key => key.SecretProtected, "not-a-valid-ciphertext"));
        }

        await this.SendSignedAsync(this._lastKey, this._lastSecret);
    }

    private async Task SendSignedAsync(
        string apiKey,
        string secret,
        TimeSpan? timestampOffset = null,
        string? sendBody = null,
        string signedQuery = "",
        string? sentQuery = null,
        bool omitSignature = false,
        string? forcedSignature = null,
        string? signedBody = null,
        string? forcedTimestamp = null)
    {
        var timestamp = testBase.Factory.TimeProvider.GetUtcNow().Add(timestampOffset ?? TimeSpan.Zero).ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, EchoPath + (sentQuery ?? signedQuery))
        {
            Content = new StringContent(sendBody ?? Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Api-Key", apiKey);
        request.Headers.Add("X-Timestamp", forcedTimestamp ?? timestamp.ToString());
        if (!omitSignature)
        {
            request.Headers.Add("X-Signature", forcedSignature ?? Sign(secret, "POST", EchoPath + signedQuery, timestamp, signedBody ?? Body));
        }

        testBase.LastResponse = await testBase.Client.SendAsync(request);
        var text = await testBase.LastResponse.Content.ReadAsStringAsync();
        testBase.SetLastBody(text);
    }
}
