extern alias admin;
extern alias identity;

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using identity::IdentityApi.Entities;
using identity::IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ActivityLogsSteps(DeveloperApiTestBase testBase) : IAsyncDisposable
{
    private readonly List<string> _issuedSecrets = [];
    private readonly List<(Guid Id, string Name, string Ip, string Email)> _admins = [];
    private readonly List<string> _cleanupTriggerNames = [];
    private JsonElement _adminAuditResponse;

    [AfterScenario]
    public async Task CleanupTriggersAsync()
    {
        if (this._cleanupTriggerNames.Count == 0)
        {
            return;
        }

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        foreach (var trigger in this._cleanupTriggerNames)
        {
            await using var cmd = new NpgsqlCommand($"drop trigger if exists {trigger} on audit_logs;", conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public ValueTask DisposeAsync() => new(this.CleanupTriggersAsync());

    [When("開發者 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的變更歷史，第 (\\d+) 頁、每頁 (\\d+) 筆")]
    public Task When查詢變更歷史(string developer, string project, int page, int pageSize) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/activity-logs?page={page}&pageSize={pageSize}",
            testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 查詢不存在的專案變更歷史")]
    public Task When查詢不存在專案(string developer) =>
        testBase.SendAsync(
            HttpMethod.Get,
            $"/api/v1/applications/{Guid.NewGuid()}/activity-logs?page=1&pageSize=20",
            testBase.TokenFor(developer));

    [Given("資料庫暫時拒絕寫入專案 \"([^\"]*)\" 的稽核紀錄")]
    public async Task Given拒絕寫入稽核(string project)
    {
        var appId = testBase.ApplicationIds[project];
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var fnName = $"reject_audit_{suffix}";
        var triggerName = $"trg_reject_audit_{suffix}";
        this._cleanupTriggerNames.Add(triggerName);

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"""
             create function {fnName}() returns trigger language plpgsql as $$
             begin
                 if new.target_id = '{appId}' then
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

    [Then("專案 \"([^\"]*)\" 的變更狀態應維持原狀 \"([^\"]*)\"")]
    public async Task Then變更狀態維持原狀(string project, string operation)
    {
        var appId = testBase.ApplicationIds[project];
        var token = testBase.TokenFor("Alice");

        switch (operation)
        {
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

    [Then("變更歷史總筆數應為 (\\d+)，本頁應有 (\\d+) 筆，第 (\\d+) 筆動作為 \"([^\"]*)\"")]
    public void Then分頁與順序(int total, int pageCount, int index, string action)
    {
        Assert.Equal(total, testBase.LastBody.GetProperty("total").GetInt32());
        var items = testBase.LastBody.GetProperty("items");
        Assert.Equal(pageCount, items.GetArrayLength());
        Assert.Equal(action, items[index - 1].GetProperty("action").GetString());
    }

    [Then("變更歷史應依序包含下列動作與操作者，且摘要包含關鍵字:")]
    public void Then動作與摘要(Table table)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(table.Rows.Count, items.Count);
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            Assert.Equal(row["動作"], items[i].GetProperty("action").GetString());
            Assert.Equal(row["操作者"], items[i].GetProperty("actor").GetString());
            Assert.Contains(row["摘要關鍵字"], items[i].GetProperty("summary").GetString());
        }
    }

    [Then("變更歷史回應與資料庫稽核紀錄皆不應包含已發行憑據的明文與 SHA-256 雜湊")]
    public async Task Then不含明文與雜湊()
    {
        // 從資料庫取得所有為此情境寫入的 secret / apiKey / apiSecret 明文與雜湊比對
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var keyRows = await db.ApiKeys.AsNoTracking().ToListAsync();
        var hashes = keyRows.Select(k => k.KeyHash).ToList();

        // 同時讀取目前測試中 audit_logs 的完整文字
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select coalesce(string_agg(concat_ws(' ', before_json::text, after_json::text, details_json::text), ' '), '') from audit_logs", conn);
        var auditText = (string)(await cmd.ExecuteScalarAsync())!;

        foreach (var secret in this._issuedSecrets)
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
    }

    [AfterStep]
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

        if (testBase.LastBody.TryGetProperty("apiKey", out var k) && k.GetString() is { } apiKey)
        {
            this._issuedSecrets.Add(apiKey);
        }

        if (testBase.LastBody.TryGetProperty("apiSecret", out var apiSec) && apiSec.GetString() is { } apiSecret)
        {
            this._issuedSecrets.Add(apiSecret);
        }
    }

    [Given("資料庫已有管理員 \"([^\"]*)\"（Email \"([^\"]*)\"，IP \"([^\"]*)\"）停用專案 \"([^\"]*)\" 的稽核紀錄")]
    public async Task Given管理員停用稽核(string adminName, string adminEmail, string ip, string project)
    {
        var adminId = Guid.NewGuid();
        this._admins.Add((adminId, adminName, ip, adminEmail));
        var appId = testBase.ApplicationIds[project].ToString();
        var clientId = testBase.ClientIds[project];
        var details = JsonSerializer.Serialize(new
        {
            reason = "違反服務條款",
            clientId,
            revokedApiKeys = 2,
            revokedAuthorizations = 5,
            revokedTokens = 8,
        });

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

    [Then("變更歷史回應不應包含管理員 \"([^\"]*)\" 的識別碼、Email 與 IP")]
    public void Then不含管理員個資(string adminName)
    {
        var admin = this._admins.Single(a => a.Name == adminName);
        Assert.DoesNotContain(admin.Id.ToString(), testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(admin.Email, testBase.LastBodyText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(admin.Ip, testBase.LastBodyText);
        Assert.DoesNotContain(admin.Name, testBase.LastBodyText);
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

    [When("平台管理員查詢專案 \"([^\"]*)\" 的後台稽核紀錄")]
    public async Task When管理員查詢後台稽核(string project)
    {
        var adminId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var identityOptions = new DbContextOptionsBuilder<IdentityApiDbContext>()
            .UseNpgsql(TestRunHooks.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using (var identityDb = new IdentityApiDbContext(identityOptions))
        {
            identityDb.Members.Add(new Member
            {
                Id = adminId,
                Email = $"{adminId:N}@admin.test",
                DisplayName = "Admin",
                Status = MemberStatus.Active,
                Role = "admin",
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = now,
            });
            identityDb.Sessions.Add(new Session { Id = sessionId, MemberId = adminId, CreatedAt = now, LastSeenAt = now });
            await identityDb.SaveChangesAsync();
        }

        await using var adminFactory = new AdminApiQueryFactory(TestRunHooks.ConnectionString);
        using var adminClient = adminFactory.CreateClient();
        var adminToken = TestJwtIssuer.CreateWithSubject(
            adminId.ToString(),
            scope: "openid profile admin_api",
            role: "admin",
            sessionId: sessionId);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/admin/audit-logs?targetId={testBase.ApplicationIds[project]}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var response = await adminClient.SendAsync(request);
        Assert.Equal(200, (int)response.StatusCode);
        this._adminAuditResponse = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    [Then("後台稽核紀錄應包含動作 \"([^\"]*)\" 與 \"([^\"]*)\"")]
    public void Then後台稽核包含動作(string action1, string action2)
    {
        var actions = this._adminAuditResponse.GetProperty("items")
            .EnumerateArray()
            .Select(x => x.GetProperty("action").GetString())
            .ToHashSet();
        Assert.Contains(action1, actions);
        Assert.Contains(action2, actions);
    }
}
