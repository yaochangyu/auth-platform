extern alias admin;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using admin::AdminApi.Infrastructure;
using AuthShared;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ActivityLogsSteps(DeveloperApiTestBase testBase) : IAsyncDisposable
{
    private readonly List<string> _issuedSecrets = [];
    private readonly List<string> _secretPrefixes = [];
    private readonly List<string> _keyPrefixes = [];
    private readonly List<(Guid Id, string Name, string Ip, string Email, string Reason, Guid? SuspendedMemberId)> _admins = [];
    private readonly List<string> _cleanupFunctions = [];
    private (int Status1, int Status2) _concurrentStatuses;

    [AfterScenario]
    public async Task CleanupTriggersAsync()
    {
        if (this._cleanupFunctions.Count == 0)
        {
            return;
        }

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        foreach (var fnName in this._cleanupFunctions)
        {
            await using var cmd = new NpgsqlCommand($"drop function if exists {fnName}() cascade;", conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public ValueTask DisposeAsync() => new(this.CleanupTriggersAsync());

    [When("開發者 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的變更歷史，第 (-?\\d+) 頁、每頁 (-?\\d+) 筆")]
    public Task When查詢變更歷史(string developer, string project, int page, int pageSize) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/activity-logs?page={page}&pageSize={pageSize}",
            testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的變更歷史（不帶分頁參數）")]
    public Task When查詢變更歷史無參數(string developer, string project) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/activity-logs",
            testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 查詢不存在的專案變更歷史")]
    public Task When查詢不存在專案(string developer) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{Guid.NewGuid()}/activity-logs?page=1&pageSize=20",
            testBase.TokenFor(developer));

    [When("未帶 Token 查詢專案 \"([^\"]*)\" 的變更歷史")]
    public Task When未帶Token查詢(string project) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/activity-logs",
            token: null);

    [When("開發者 \"([^\"]*)\" 以缺少 \"([^\"]*)\" 範疇的 Token 查詢專案 \"([^\"]*)\" 的變更歷史")]
    public Task When缺範疇查詢(string developer, string _, string project) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/activity-logs",
            TestJwtIssuer.Create(testBase.MemberId(developer), scope: "openid profile"));

    [When("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 產生第 \\d+ 組 Client Secret")]
    public Task When產生第幾組Secret(string developer, string project) =>
        testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client/secrets",
            testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 建立失敗的 API Key（空名稱）")]
    public Task When建立失敗ApiKey(string developer, string project) =>
        testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/api-keys",
            testBase.TokenFor(developer),
            new { name = "", environment = "Live", scopes = new[] { "profile" } });

    [When("開發者 \"([^\"]*)\" 將專案 \"([^\"]*)\" 修改為名稱 \"([^\"]*)\"、用途 \"([^\"]*)\" 並重新送審，OAuth 設定不變")]
    public Task When重送OAuth不變(string developer, string project, string newName, string newPurpose) =>
        testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/resubmit",
            testBase.TokenFor(developer),
            new
            {
                name = newName,
                description = "補充後的簡介",
                contactEmail = "dev@example.com",
                purpose = newPurpose,
                organizationName = "重送團隊",
                oauthClient = new
                {
                    clientType = "Public",
                    redirectUris = new[] { "https://app.example.com/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid", "profile" },
                },
            });

    [Given("專案 \"([^\"]*)\" 視操作準備退件狀態 \"([^\"]*)\"")]
    public async Task Given視操作準備退件(string project, string operation)
    {
        if (operation != "重新送審")
        {
            return;
        }

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[project];
        await db.Applications.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, ApplicationStatus.Rejected)
                .SetProperty(a => a.ReviewComment, "需補充說明"));
    }

    [Given("資料庫暫時拒絕寫入開發者 \"([^\"]*)\" 的稽核紀錄")]
    public async Task Given拒絕寫入開發者稽核(string developer)
    {
        var memberId = testBase.MemberId(developer);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var fnName = $"reject_audit_{suffix}";
        var triggerName = $"trg_reject_audit_{suffix}";
        this._cleanupFunctions.Add(fnName);

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"""
             create function {fnName}() returns trigger language plpgsql as $$
             begin
                 if new.actor_member_id = '{memberId}' then
                     raise exception '模擬稽核資料表無法寫入';
                 end if;
                 return new;
             end
             $$;
             create trigger {triggerName} before insert on audit_logs
                 for each row execute function {fnName}();
             """,
            conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("開發者 \"([^\"]*)\" 對專案 \"([^\"]*)\" 執行應失敗的變更 \"([^\"]*)\"")]
    public async Task When執行應失敗變更(string developer, string project, string operation)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor(developer);

        switch (operation)
        {
            case "建立專案":
                await testBase.SendAsync(HttpMethod.Post, "/api/v1/applications", token, new
                {
                    name = "失敗建立應用",
                    description = "測試簡介",
                    contactEmail = "dev@example.com",
                    purpose = "測試用途",
                    oauthClient = new
                    {
                        clientType = "Confidential",
                        redirectUris = new[] { "https://fail-create.example.com/cb" },
                        postLogoutRedirectUris = Array.Empty<string>(),
                        scopes = new[] { "openid", "profile" },
                    },
                });
                break;
            case "重新送審":
                await testBase.SendAsync(HttpMethod.Post, $"/api/v1/applications/{appId}/resubmit", token, new
                {
                    name = "失敗重送名稱",
                    description = "測試簡介",
                    contactEmail = "dev@example.com",
                    purpose = "失敗重送用途",
                    oauthClient = new
                    {
                        clientType = "Confidential",
                        redirectUris = new[] { "https://fail-resubmit.example.com/cb" },
                        postLogoutRedirectUris = Array.Empty<string>(),
                        scopes = new[] { "openid", "profile", "email" },
                    },
                });
                break;
            case "發行 Client Secret":
                await testBase.SendAsync(HttpMethod.Post, $"/api/v1/applications/{appId}/oauth-client/secrets", token);
                break;
            case "作廢 Client Secret":
            {
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
                var secretId = testBase.LastBody.GetProperty("secrets")[0].GetProperty("id").GetGuid();
                await testBase.SendAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/oauth-client/secrets/{secretId}", token);
                break;
            }
            case "發行 API Key":
                await testBase.SendAsync(HttpMethod.Post, $"/api/v1/applications/{appId}/api-keys", token, new
                {
                    name = "應失敗金鑰",
                    environment = "Live",
                    scopes = new[] { "profile" },
                });
                break;
            case "撤銷 API Key":
            {
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/api-keys", token);
                var keyId = testBase.LastBody.GetProperty("items")[0].GetProperty("id").GetGuid();
                await testBase.SendAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/api-keys/{keyId}", token);
                break;
            }
            case "更新 OAuth 設定":
                await testBase.SendAsync(HttpMethod.Put, $"/api/v1/applications/{appId}/oauth-client", token, new
                {
                    clientType = "Confidential",
                    redirectUris = new[] { "https://changed.example.com/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid", "profile", "email" },
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, "未知的變更操作");
        }
    }

    [Then("回應內容不應包含任何憑據前綴明文")]
    public void Then不含憑據明文()
    {
        Assert.DoesNotMatch(@"\b(cs|as|ak_live|ak_test)_[A-Za-z0-9_-]{20,}", testBase.LastBodyText);
    }

    [Then("專案 \"([^\"]*)\" 的變更狀態應維持原狀 \"([^\"]*)\"")]
    public async Task Then變更狀態維持原狀(string project, string operation)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor("Alice");

        switch (operation)
        {
            case "建立專案":
                await testBase.SendAsync(HttpMethod.Get, "/api/v1/applications", token);
                Assert.DoesNotContain("失敗建立應用", testBase.LastBodyText);
                await using (var scope = testBase.Factory.Services.CreateAsyncScope())
                {
                    var clients = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
                    await foreach (var c in clients.ListAsync())
                    {
                        Assert.NotEqual("失敗建立應用", await clients.GetDisplayNameAsync(c));
                    }
                }
                break;
            case "重新送審":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}", token);
                Assert.Equal("Rejected", testBase.LastBody.GetProperty("status").GetString());
                Assert.Equal(project, testBase.LastBody.GetProperty("name").GetString());
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
                Assert.Equal(
                    ["https://app.example.com/callback"],
                    testBase.LastBody.GetProperty("redirectUris").EnumerateArray().Select(x => x.GetString()).ToList());
                break;
            case "發行 Client Secret":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
                Assert.Equal(1, testBase.LastBody.GetProperty("secrets").GetArrayLength());
                break;
            case "作廢 Client Secret":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
                Assert.Equal("Active", testBase.LastBody.GetProperty("secrets")[0].GetProperty("status").GetString());
                break;
            case "發行 API Key":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/api-keys", token);
                Assert.Equal(1, testBase.LastBody.GetProperty("items").GetArrayLength());
                break;
            case "撤銷 API Key":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/api-keys", token);
                Assert.Equal("Active", testBase.LastBody.GetProperty("items")[0].GetProperty("status").GetString());
                break;
            case "更新 OAuth 設定":
                await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
                var uris = testBase.LastBody.GetProperty("redirectUris").EnumerateArray().Select(x => x.GetString()).ToList();
                Assert.Equal(["https://app.example.com/callback"], uris);
                break;
        }
    }

    [Then("變更歷史總筆數應為 (\\d+)")]
    public void Then總筆數(int expected)
    {
        Assert.True(testBase.LastBody.TryGetProperty("total", out var prop), $"回應缺少 total：{testBase.LastBodyText}");
        Assert.Equal(expected, prop.GetInt32());
    }

    [Then("回應頁碼應為 (\\d+)、每頁筆數應為 (\\d+)、總筆數應為 (\\d+)")]
    public void Then回應分頁預設(int page, int pageSize, int total)
    {
        Assert.Equal(page, testBase.LastBody.GetProperty("page").GetInt32());
        Assert.Equal(pageSize, testBase.LastBody.GetProperty("pageSize").GetInt32());
        Assert.Equal(total, testBase.LastBody.GetProperty("total").GetInt32());
    }

    [Then("回應頁碼應為 (\\d+)、每頁筆數應為 (\\d+)、本頁應有 (\\d+) 筆、總筆數應為 (\\d+)")]
    public void Then回應分頁夾取(int page, int pageSize, int count, int total)
    {
        Assert.Equal(page, testBase.LastBody.GetProperty("page").GetInt32());
        Assert.Equal(pageSize, testBase.LastBody.GetProperty("pageSize").GetInt32());
        Assert.Equal(count, testBase.LastBody.GetProperty("items").GetArrayLength());
        Assert.Equal(total, testBase.LastBody.GetProperty("total").GetInt32());
    }

    [Then("變更歷史總筆數應為 (\\d+)，本頁應有 (\\d+) 筆，第 (\\d+) 筆動作為 \"([^\"]*)\"")]
    public void Then分頁與順序(int total, int pageCount, int index, string action)
    {
        Assert.Equal(total, testBase.LastBody.GetProperty("total").GetInt32());
        var items = testBase.LastBody.GetProperty("items");
        Assert.Equal(pageCount, items.GetArrayLength());
        Assert.Equal(action, items[index - 1].GetProperty("action").GetString());
    }

    [Then("變更歷史應依序包含下列動作與操作者，且摘要為:")]
    public void Then動作與摘要(Table table)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(table.Rows.Count, items.Count);
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            var summary = this.ResolvePlaceholder(row["摘要"]);
            Assert.Equal(row["動作"], items[i].GetProperty("action").GetString());
            Assert.Equal(row["操作者"], items[i].GetProperty("actor").GetString());
            Assert.Equal(summary, items[i].GetProperty("summary").GetString());
        }
    }

    private string ResolvePlaceholder(string value)
    {
        for (var i = 0; i < this._secretPrefixes.Count; i++)
        {
            value = value.Replace($"{{第{i + 1}組Secret前綴}}", this._secretPrefixes[i]);
        }

        return this._keyPrefixes.Count > 0 ? value.Replace("{第1把Key前綴}", this._keyPrefixes[0]) : value;
    }

    [Then("變更歷史回應不應包含 \"([^\"]*)\"")]
    public void Then回應不應包含(string forbidden) =>
        Assert.DoesNotContain(forbidden, testBase.LastBodyText);

    [Then("變更歷史回應與資料庫稽核紀錄皆不應包含 \"([^\"]*)\"")]
    public async Task Then回應與資料庫皆不應包含(string forbidden)
    {
        Assert.DoesNotContain(forbidden, testBase.LastBodyText);
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select coalesce(string_agg(concat_ws(' ', before_json::text, after_json::text, details_json::text), ' '), '') from audit_logs", conn);
        var auditText = (string)(await cmd.ExecuteScalarAsync())!;
        Assert.DoesNotContain(forbidden, auditText);
    }

    [Then("資料庫中專案 \"([^\"]*)\" 最新一筆稽核紀錄的 before_json 應為 null")]
    public async Task Then最新稽核Before為Null(string project)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select before_json is null from audit_logs where target_id = @id order by id desc limit 1", conn);
        cmd.Parameters.AddWithValue("id", appId);
        Assert.True((bool)(await cmd.ExecuteScalarAsync())!);
    }

    [Then("資料庫中專案 \"([^\"]*)\" 最新一筆 \"([^\"]*)\" 稽核紀錄的前後值應為:")]
    public async Task ThenOAuth稽核前後值(string project, string action, Table table)
    {
        var (before, after) = await this.ReadLatestValuesAsync(project, action);
        var expectedKeys = table.Rows.Select(row => row["欄位"]).Order().ToList();
        Assert.Equal(expectedKeys, before.EnumerateObject().Select(p => p.Name).Order().ToList());
        Assert.Equal(expectedKeys, after.EnumerateObject().Select(p => p.Name).Order().ToList());

        static string Flatten(JsonElement value) => value.ValueKind == JsonValueKind.Array
            ? string.Join("、", value.EnumerateArray().Select(x => x.GetString()))
            : value.GetString()!;

        foreach (var row in table.Rows)
        {
            Assert.Equal(row["變更前"], Flatten(before.GetProperty(row["欄位"])));
            Assert.Equal(row["變更後"], Flatten(after.GetProperty(row["欄位"])));
        }
    }

    [Then("專案 \"([^\"]*)\" 最新一筆稽核紀錄的網址應與 OAuth Client 實際保存的一致")]
    public async Task Then稽核網址等於實際保存(string project)
    {
        var (_, after) = await this.ReadLatestValuesAsync(project, "application.oauth_config_update");
        await testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client",
            testBase.TokenFor("Alice"));

        foreach (var property in new[] { "redirectUris", "postLogoutRedirectUris" })
        {
            var saved = testBase.LastBody.GetProperty(property).EnumerateArray().Select(x => x.GetString()).Order(StringComparer.Ordinal).ToList();
            Assert.Single(saved);
            Assert.Equal(saved, after.GetProperty(property).EnumerateArray().Select(x => x.GetString()).ToList());
        }
    }

    [Given("讀取稽核紀錄暫時失敗")]
    public async Task Given讀取稽核失敗()
    {
        await testBase.StopAsync();
        testBase.Start(factory => factory.DbInterceptors.Add(new AuditReadFaultInterceptor()));
    }

    [Then("Problem Details 的標題應為 \"([^\"]*)\"")]
    public void Then標題(string title) => Assert.Equal(title, testBase.LastBody.GetProperty("title").GetString());

    private async Task<(JsonElement Before, JsonElement After)> ReadLatestValuesAsync(string project, string action)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select before_json::text, after_json::text from audit_logs where target_id = @id and action = @action order by id desc limit 1",
            conn);
        cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project].ToString());
        cmd.Parameters.AddWithValue("action", action);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (
            JsonSerializer.Deserialize<JsonElement>(reader.GetString(0)),
            JsonSerializer.Deserialize<JsonElement>(reader.GetString(1)));
    }

    [Then("資料庫中專案 \"([^\"]*)\" 最新一筆稽核紀錄的 details_json 應包含 clearedSecrets 為 (\\d+)")]
    public async Task ThenClearedSecrets(string project, int expected)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select details_json::text from audit_logs where target_id = @id order by id desc limit 1", conn);
        cmd.Parameters.AddWithValue("id", appId);
        var json = (string)(await cmd.ExecuteScalarAsync())!;
        var doc = JsonSerializer.Deserialize<JsonElement>(json);
        Assert.Equal(expected, doc.GetProperty("clearedSecrets").GetInt32());
    }

    [Then("變更歷史第 (\\d+) 筆的摘要應包含 \"([^\"]*)\"")]
    public void Then第N筆摘要包含(int index, string text)
    {
        var item = testBase.LastBody.GetProperty("items")[index - 1];
        Assert.Contains(text, item.GetProperty("summary").GetString());
    }

    [Then("變更歷史第 (\\d+) 筆的摘要應依序包含數字 \"(\\d+)\"、\"(\\d+)\"、\"(\\d+)\"")]
    public void Then第N筆摘要含三數字(int index, string n1, string n2, string n3)
    {
        var summary = testBase.LastBody.GetProperty("items")[index - 1].GetProperty("summary").GetString()!;
        Assert.Matches($"{n1}.*{n2}.*{n3}", summary);
    }

    [When("外部交易鎖住專案 \"([^\"]*)\" 的第 1 把 API Key 後，開發者 \"([^\"]*)\" 同時送出兩次撤銷 API Key")]
    public async Task When同時撤銷ApiKey(string project, string developer)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor(developer);
        await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/api-keys", token);
        var keyId = testBase.LastBody.GetProperty("items")[0].GetProperty("id").GetGuid();

        await this.RunConcurrentWhileLockedAsync(
            "select id from developer_api_keys where id = @id for update",
            cmd => cmd.Parameters.AddWithValue("id", keyId),
            () => this.SendStatusAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/api-keys/{keyId}", token));
    }

    [Then("兩次撤銷 API Key 應為一個 204 與一個 404，且專案 \"([^\"]*)\" 的 \"([^\"]*)\" 稽核紀錄恰有 (\\d+) 筆")]
    public async Task Then兩次撤銷Key結果(string project, string action, int expectedCount)
    {
        var statuses = new[] { this._concurrentStatuses.Status1, this._concurrentStatuses.Status2 }.Order().ToArray();
        Assert.Equal([204, 404], statuses);
        Assert.Equal(expectedCount, await this.CountAuditLogsAsync(project, action));
    }

    [When("開發者 \"([^\"]*)\" 再次撤銷專案 \"([^\"]*)\" 的第 1 把 API Key")]
    public async Task When再次撤銷Key(string developer, string project)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor(developer);
        await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/api-keys", token);
        var keyId = testBase.LastBody.GetProperty("items")[0].GetProperty("id").GetGuid();
        await testBase.SendAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/api-keys/{keyId}", token);
    }

    [When("外部交易鎖住專案 \"([^\"]*)\" 的 OAuth Client 後，開發者 \"([^\"]*)\" 同時送出兩次作廢第 1 組 Secret")]
    public async Task When同時作廢Secret(string project, string developer)
    {
        var appId = testBase.ApplicationIds[project];
        var clientId = testBase.ClientIds[project];
        var token = testBase.TokenFor(developer);
        await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
        var secretId = testBase.LastBody.GetProperty("secrets")[0].GetProperty("id").GetGuid();

        await this.RunConcurrentWhileLockedAsync(
            "select id from openiddict_applications where client_id = @cid for update",
            cmd => cmd.Parameters.AddWithValue("cid", clientId),
            () => this.SendStatusAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/oauth-client/secrets/{secretId}", token));
    }

    [Then("兩次作廢 Secret 應為一個 204 與一個 404 或 409，且專案 \"([^\"]*)\" 的 \"([^\"]*)\" 稽核紀錄恰有 (\\d+) 筆")]
    public async Task Then兩次作廢Secret結果(string project, string action, int expectedCount)
    {
        var statuses = new[] { this._concurrentStatuses.Status1, this._concurrentStatuses.Status2 }.Order().ToArray();
        Assert.Equal(204, statuses[0]);
        Assert.True(statuses[1] is 404 or 409, $"預期第二個為 404 或 409，實際：{statuses[1]}");
        Assert.Equal(expectedCount, await this.CountAuditLogsAsync(project, action));
    }

    [When("開發者 \"([^\"]*)\" 再次作廢專案 \"([^\"]*)\" 的第 1 組 Secret")]
    public async Task When再次作廢Secret(string developer, string project)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor(developer);
        await testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{appId}/oauth-client", token);
        var secretId = testBase.LastBody.GetProperty("secrets")[0].GetProperty("id").GetGuid();
        await testBase.SendAsync(HttpMethod.Delete, $"/api/v1/applications/{appId}/oauth-client/secrets/{secretId}", token);
    }

    [Then("專案 \"([^\"]*)\" 的 \"([^\"]*)\" 稽核紀錄恰有 (\\d+) 筆")]
    public async Task Then稽核筆數(string project, string action, int expectedCount) =>
        Assert.Equal(expectedCount, await this.CountAuditLogsAsync(project, action));

    private async Task<int> CountAuditLogsAsync(string project, string action)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select count(*)::int from audit_logs where target_id = @id and action = @action", conn);
        cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project].ToString());
        cmd.Parameters.AddWithValue("action", action);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<int> SendStatusAsync(HttpMethod method, string url, string token)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var res = await testBase.Client.SendAsync(req);
        return (int)res.StatusCode;
    }

    private async Task RunConcurrentWhileLockedAsync(
        string lockSql,
        Action<NpgsqlCommand> bindParams,
        Func<Task<int>> sendRequest)
    {
        await using var lockConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await lockConn.OpenAsync();
        var lockTx = await lockConn.BeginTransactionAsync();
        await using var pidCmd = new NpgsqlCommand("select pg_backend_pid()", lockConn, lockTx);
        var lockPid = (int)(await pidCmd.ExecuteScalarAsync())!;

        await using (var lockCmd = new NpgsqlCommand(lockSql, lockConn, lockTx))
        {
            bindParams(lockCmd);
            await lockCmd.ExecuteScalarAsync();
        }

        var t1 = Task.Run(sendRequest);
        var t2 = Task.Run(sendRequest);

        await using var probe = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probe.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            await using var waitCmd = new NpgsqlCommand(
                """
                with recursive w(pid) as (
                    select pid from pg_stat_activity where @p = any(pg_blocking_pids(pid))
                    union
                    select a.pid from pg_stat_activity a join w on w.pid = any(pg_blocking_pids(a.pid)))
                select count(*) from w
                """,
                probe);
            waitCmd.Parameters.AddWithValue("p", lockPid);
            if ((long)(await waitCmd.ExecuteScalarAsync())! >= 2L)
            {
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, "等待兩個並行請求被鎖住逾時");
            await Task.Delay(25);
        }

        await lockTx.CommitAsync();
        await lockTx.DisposeAsync();
        var results = await Task.WhenAll(t1, t2);
        this._concurrentStatuses = (results[0], results[1]);
    }

    [Then("變更歷史回應與資料庫稽核紀錄皆不應包含已發行憑據的明文、雜湊與保護密文")]
    public async Task Then不含明文雜湊與密文()
    {
        var distinctSecrets = this._issuedSecrets.Distinct().ToList();
        Assert.Equal(3, distinctSecrets.Count);

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var keyRows = await db.ApiKeys.AsNoTracking().ToListAsync();
        var hashes = keyRows.Select(k => k.KeyHash).ToList();
        var protectedSecrets = keyRows.Select(k => k.SecretProtected).ToList();

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select coalesce(string_agg(concat_ws(' ', before_json::text, after_json::text, details_json::text), ' '), '') from audit_logs", conn);
        var auditText = (string)(await cmd.ExecuteScalarAsync())!;

        foreach (var secret in distinctSecrets)
        {
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
            Assert.DoesNotContain(secret, testBase.LastBodyText);
            Assert.DoesNotContain(sha256, testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, auditText);
            Assert.DoesNotContain(sha256, auditText, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var hash in hashes)
        {
            Assert.DoesNotContain(hash, testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(hash, auditText, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var enc in protectedSecrets)
        {
            Assert.DoesNotContain(enc, testBase.LastBodyText);
            Assert.DoesNotContain(enc, auditText);
        }
    }

    [AfterStep("activity_logs")]
    public void CaptureIssuedPlaintextSecrets()
    {
        if (testBase.LastResponse?.IsSuccessStatusCode != true || testBase.LastBody.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (testBase.LastBody.TryGetProperty("secret", out var s) && s.GetString() is { } secret)
        {
            this._issuedSecrets.Add(secret);
        }

        if (testBase.LastBody.TryGetProperty("prefix", out var p) && p.GetString() is { } prefix)
        {
            if (testBase.LastBody.TryGetProperty("secret", out _) && !this._secretPrefixes.Contains(prefix))
            {
                this._secretPrefixes.Add(prefix);
            }
            else if (testBase.LastBody.TryGetProperty("apiKey", out _) && !this._keyPrefixes.Contains(prefix))
            {
                this._keyPrefixes.Add(prefix);
            }
        }

        if (testBase.LastBody.TryGetProperty("apiKey", out var k) && k.GetString() is { } apiKey)
        {
            this._issuedSecrets.Add(apiKey);
        }

        if (testBase.LastBody.TryGetProperty("apiSecret", out var apiSec) && apiSec.GetString() is { } apiSecret)
        {
            this._issuedSecrets.Add(apiSecret);
        }

        // 推進時間讓連續操作有明確的時間先後
        testBase.Factory.TimeProvider.Advance(TimeSpan.FromSeconds(1));
    }

    [Given("資料庫已有 \"([^\"]*)\"（管理員 \"([^\"]*)\"，Email \"([^\"]*)\"，IP \"([^\"]*)\"，原因 \"([^\"]*)\"）停用專案 \"([^\"]*)\" 的稽核紀錄")]
    public async Task Given管理員停用稽核(string sourceKind, string adminName, string adminEmail, string ip, string reason, string project)
    {
        var adminId = Guid.NewGuid();
        Guid? suspendedMemberId = sourceKind == "會員停權連帶停用" ? Guid.NewGuid() : null;
        this._admins.Add((adminId, adminName, ip, adminEmail, reason, suspendedMemberId));
        var appId = testBase.ApplicationIds[project].ToString();
        var clientId = testBase.ClientIds[project];
        var counts = new CircuitBreakerCounts(2, 5, 8);
        var details = ApplicationCircuitBreaker.BuildSuspendAuditDetailsJson(reason, clientId, counts, suspendedMemberId);

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
            values (@at, @actor, @ip, 'application.suspend', 'application', @target, '{"status":"Active"}'::jsonb, '{"status":"Suspended"}'::jsonb, cast(@details as jsonb))
            """,
            conn);
        cmd.Parameters.AddWithValue("at", testBase.Factory.TimeProvider.GetUtcNow());
        cmd.Parameters.AddWithValue("actor", adminId);
        cmd.Parameters.AddWithValue("ip", ip);
        cmd.Parameters.AddWithValue("target", appId);
        cmd.Parameters.AddWithValue("details", details);
        await cmd.ExecuteNonQueryAsync();
    }

    [Then("變更歷史第 (\\d+) 筆的動作應為 \"([^\"]*)\"、操作者應為 \"([^\"]*)\"")]
    public void Then第N筆動作與操作者(int index, string action, string actor)
    {
        var item = testBase.LastBody.GetProperty("items")[index - 1];
        Assert.Equal(action, item.GetProperty("action").GetString());
        Assert.Equal(actor, item.GetProperty("actor").GetString());
    }

    [Then("變更歷史回應不應包含管理員 \"([^\"]*)\" 的識別碼、Email、IP 與停用原因 \"([^\"]*)\"")]
    public void Then不含管理員個資與原因(string adminName, string reason)
    {
        var admin = this._admins.Single(a => a.Name == adminName);
        Assert.DoesNotContain(admin.Id.ToString(), testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(admin.Email, testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(admin.Ip, testBase.LastBodyText);
        Assert.DoesNotContain(admin.Name, testBase.LastBodyText);
        Assert.DoesNotContain(reason, testBase.LastBodyText);
        if (admin.SuspendedMemberId is { } memberId)
        {
            Assert.DoesNotContain(memberId.ToString(), testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Given("開發者 \"([^\"]*)\" 已建立狀態為 \"([^\"]*)\" 的專案 \"([^\"]*)\"")]
    public async Task Given建立特定狀態專案(string developer, string status, string name)
    {
        await testBase.SendAsync(HttpMethod.Post, "/api/v1/applications", testBase.TokenFor(developer), new
        {
            name,
            description = "狀態測試簡介",
            contactEmail = "dev@example.com",
            purpose = "狀態測試用途",
            oauthClient = new
            {
                clientType = "Public",
                redirectUris = new[] { "https://app.example.com/callback" },
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes = new[] { "openid", "profile" },
            },
        });
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
        var id = testBase.LastBody.GetProperty("id").GetGuid();
        testBase.ApplicationIds[name] = id;
        testBase.ClientIds[name] = testBase.LastBody.GetProperty("clientId").GetString()!;

        if (status == "PendingReview")
        {
            return;
        }

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var targetStatus = Enum.Parse<ApplicationStatus>(status);
        await db.Applications.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, targetStatus));
    }

    [Given("資料庫已有專案 \"([^\"]*)\" 的內部稽核紀錄，動作依序為 \"([^\"]*)\"")]
    public async Task Given內部稽核紀錄(string project, string actionsCsv)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        foreach (var action in actionsCsv.Split('、'))
        {
            await using var cmd = new NpgsqlCommand(
                """
                insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id)
                values (@at, @actor, '127.0.0.1', @action, 'application', @target)
                """,
                conn);
            cmd.Parameters.AddWithValue("at", testBase.Factory.TimeProvider.GetUtcNow());
            cmd.Parameters.AddWithValue("actor", Guid.NewGuid());
            cmd.Parameters.AddWithValue("action", action);
            cmd.Parameters.AddWithValue("target", appId);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [Given("資料庫插入一筆時間早於上述操作的 \"([^\"]*)\" 稽核紀錄於專案 \"([^\"]*)\"")]
    public async Task Given插入較早稽核(string action, string project)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        var clientId = testBase.ClientIds[project];
        var details = ApplicationCircuitBreaker.BuildSuspendAuditDetailsJson("早期停用", clientId, new CircuitBreakerCounts(0, 0, 0));
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, details_json)
            values (@at, @actor, '127.0.0.1', @action, 'application', @target, cast(@details as jsonb))
            """,
            conn);
        cmd.Parameters.AddWithValue("at", testBase.Factory.TimeProvider.GetUtcNow().AddHours(-1));
        cmd.Parameters.AddWithValue("actor", Guid.NewGuid());
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("target", appId);
        cmd.Parameters.AddWithValue("details", details);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("開發者 \"([^\"]*)\" 透過受信任代理轉送 IP \"([^\"]*)\" 將專案 \"([^\"]*)\" 設為 Confidential Client")]
    public Task When受信任代理轉送(string developer, string forwardedIp, string project) =>
        this.SetConfidentialViaProxyAsync(developer, forwardedIp, project, ["openid", "profile"]);

    [When("開發者 \"([^\"]*)\" 透過受信任代理轉送 IP \"([^\"]*)\" 將專案 \"([^\"]*)\" 設為 Confidential Client，範疇 \"([^\"]*)\"")]
    public Task When受信任代理轉送(string developer, string forwardedIp, string project, string scope) =>
        this.SetConfidentialViaProxyAsync(developer, forwardedIp, project, [scope]);

    [When("開發者 \"([^\"]*)\" 從不受信任來源 \"([^\"]*)\" 偽造轉送 IP \"([^\"]*)\" 為專案 \"([^\"]*)\" 產生 Client Secret")]
    [When("開發者 \"([^\"]*)\" 從受信任網段內的代理 \"([^\"]*)\" 轉送 IP \"([^\"]*)\" 為專案 \"([^\"]*)\" 產生 Client Secret")]
    public Task When指定來源轉送(string developer, string remoteIp, string forwardedIp, string project)
    {
        testBase.Factory.RemoteIp = IPAddress.Parse(remoteIp);
        return testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client/secrets",
            testBase.TokenFor(developer),
            headers: new Dictionary<string, string> { ["X-Forwarded-For"] = forwardedIp });
    }

    private Task SetConfidentialViaProxyAsync(string developer, string forwardedIp, string project, string[] scopes)
    {
        testBase.Factory.RemoteIp = IPAddress.Parse(DeveloperApiWebApplicationFactory.TrustedProxyIp);
        return testBase.SendAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client",
            testBase.TokenFor(developer),
            new
            {
                clientType = "Confidential",
                redirectUris = new[] { "https://app.example.com/callback" },
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes,
            },
            new Dictionary<string, string> { ["X-Forwarded-For"] = forwardedIp });
    }

    [Given("測試伺服器改以信任網段 \"([^\"]*)\" 重新啟動")]
    public Task Given信任網段(string network) => testBase.RestartWithAsync("Auth:TrustedNetworks:0", network);

    [Given("連線沒有來源位址")]
    public void Given沒有來源位址() => testBase.Factory.RemoteIp = null;

    [Then("Problem Details 的類型應為 \"([^\"]*)\"")]
    public void Then類型(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("type").GetString());

    [Then("資料庫中專案 \"([^\"]*)\" 最新一筆稽核紀錄的 client_ip 應為 \"([^\"]*)\"")]
    public async Task Then最新ClientIp(string project, string expectedIp)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select client_ip from audit_logs where target_id = @id order by id desc limit 1", conn);
        cmd.Parameters.AddWithValue("id", appId);
        Assert.Equal(expectedIp, (string)(await cmd.ExecuteScalarAsync())!);
    }

    [Then("AdminApiDbContext 的 AuditLogs 應包含專案 \"([^\"]*)\" 由開發者 \"([^\"]*)\" 執行的 \"([^\"]*)\" 與 \"([^\"]*)\" 紀錄")]
    public async Task ThenAdminDbContext可查到(string project, string developer, string action1, string action2)
    {
        var appId = testBase.ApplicationIds[project].ToString();
        var memberId = testBase.MemberId(developer);
        var options = new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(TestRunHooks.ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var adminDb = new AdminApiDbContext(options);
        var logs = await adminDb.AuditLogs
            .AsNoTracking()
            .Where(x => x.TargetId == appId)
            .ToListAsync();

        foreach (var action in new[] { action1, action2 })
        {
            var entry = logs.FirstOrDefault(x => x.Action == action);
            Assert.NotNull(entry);
            Assert.Equal("application", entry.TargetType);
            Assert.Equal(appId, entry.TargetId);
            Assert.Equal(memberId, entry.ActorMemberId);
            Assert.False(string.IsNullOrWhiteSpace(entry.ClientIp));
            Assert.NotNull(entry.AfterJson);
        }
    }

    [Then("AdminApiDbContext 中 Secret 發行紀錄的前後值只含實際的 secretId 與前綴，OAuth 設定紀錄的 clientType 由 \"([^\"]*)\" 改為 \"([^\"]*)\"")]
    public async Task ThenAdminDbContext前後值(string beforeType, string afterType)
    {
        var appId = testBase.ApplicationIds.Values.Single().ToString();
        var options = new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(TestRunHooks.ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var adminDb = new AdminApiDbContext(options);
        var logs = await adminDb.AuditLogs.AsNoTracking().Where(x => x.TargetId == appId).OrderBy(x => x.Id).ToListAsync();

        var issue = logs.Single(x => x.Action == "application.secret_issue");
        Assert.Null(issue.BeforeJson);
        var issued = JsonSerializer.Deserialize<JsonElement>(issue.AfterJson!);
        Assert.Equal(["prefix", "secretId"], issued.EnumerateObject().Select(p => p.Name).Order().ToList());
        Assert.Equal(this._secretPrefixes.Single(), issued.GetProperty("prefix").GetString());

        var config = logs.Last(x => x.Action == "application.oauth_config_update");
        Assert.Equal(beforeType, JsonSerializer.Deserialize<JsonElement>(config.BeforeJson!).GetProperty("clientType").GetString());
        Assert.Equal(afterType, JsonSerializer.Deserialize<JsonElement>(config.AfterJson!).GetProperty("clientType").GetString());
    }

    [Then("變更歷史第 (\\d+) 筆的摘要應為 \"([^\"]*)\"")]
    public void Then第N筆摘要為(int index, string expected) =>
        Assert.Equal(expected, testBase.LastBody.GetProperty("items")[index - 1].GetProperty("summary").GetString());

    [Then("資料庫中專案 \"([^\"]*)\" 最新一筆稽核紀錄的 details_json 應不含 clearedSecrets")]
    public async Task Then最新稽核Details不含ClearedSecrets(string project)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select coalesce(not jsonb_exists(details_json, 'clearedSecrets'), true) from audit_logs where target_id = @id order by id desc limit 1", conn);
        cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project].ToString());
        Assert.True((bool)(await cmd.ExecuteScalarAsync())!);
    }
}
