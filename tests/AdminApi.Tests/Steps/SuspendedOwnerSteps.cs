extern alias identity;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using AdminApi.Tests.Support;
using AuthShared;
using identity::IdentityApi.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace AdminApi.Tests.Steps;

[Binding]
public class SuspendedOwnerSteps(AdminApiTestBase testBase, AdminSteps adminSteps)
{
    private const string ApplicationsUrl = "/api/v1/admin/applications";

    private NpgsqlConnection? _lockConn;
    private NpgsqlTransaction? _lockTx;
    private Task<HttpResponseMessage>? _pendingApproval;

    [AfterScenario("suspended-owner-application-review")]
    [AfterScenario("stale-review-lock")]
    public async Task CleanupLockAsync()
    {
        if (this._lockTx is not null)
        {
            await this._lockTx.DisposeAsync();
            this._lockTx = null;
        }

        if (this._lockConn is not null)
        {
            await this._lockConn.DisposeAsync();
            this._lockConn = null;
        }
    }

    [Given("平台上有應用專案 \"([^\"]*)\"，擁有者 \"([^\"]*)\"（狀態為 \"([^\"]*)\"），狀態 \"([^\"]*)\"")]
    public async Task Given有專案與擁有者狀態(string name, string owner, string ownerStatus, string appStatus)
    {
        testBase.EnsureMember(owner, Enum.Parse<MemberStatus>(ownerStatus));
        testBase.SetMemberStatus(owner, Enum.Parse<MemberStatus>(ownerStatus));
        await adminSteps.Given有專案(name, owner, appStatus);
    }

    [Given("專案 \"([^\"]*)\" 已建立對應狀態的 OAuth Client")]
    public async Task Given對應狀態OAuthClient(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var app = await dbContext.Applications.SingleAsync(a => a.Id == testBase.Applications[project].Id);

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = app.ClientId,
            DisplayName = project,
            ClientType = ClientTypes.Confidential,
            ClientSecret = "placeholder-secret",
            ConsentType = ConsentTypes.Explicit,
            RedirectUris = { new Uri("https://app.example.com/cb") },
            Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token },
        };
        if (app.Status == ApplicationStatus.PendingReview)
        {
            descriptor.Properties[ClientProperties.PendingApproval] = JsonSerializer.SerializeToElement(true);
        }
        else if (app.Status == ApplicationStatus.Suspended)
        {
            descriptor.Properties[ClientProperties.Suspended] = JsonSerializer.SerializeToElement(true);
        }

        await clients.CreateAsync(descriptor);
    }

    [Given("擁有者 \"([^\"]*)\" 的狀態已恢復為 \"([^\"]*)\"")]
    public void Given擁有者恢復(string owner, string status) =>
        testBase.SetMemberStatus(owner, Enum.Parse<MemberStatus>(status));

    [Given("測試連線先鎖住擁有者 \"([^\"]*)\" 並改為 \"([^\"]*)\"（尚未提交）")]
    public async Task Given鎖住擁有者未提交(string owner, string status)
    {
        this._lockConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await this._lockConn.OpenAsync();
        this._lockTx = await this._lockConn.BeginTransactionAsync();

        var ownerId = testBase.MemberId(owner);
        var statusInt = (int)Enum.Parse<MemberStatus>(status);
        await using var cmd = new NpgsqlCommand("update members set status = @s where id = @id", this._lockConn, this._lockTx);
        cmd.Parameters.AddWithValue("s", statusInt);
        cmd.Parameters.AddWithValue("id", ownerId);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("管理員 \"([^\"]*)\" 非同步送出將專案 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public async Task When非同步送出狀態變更(string admin, string project, string status, string reason)
    {
        var reviewVersion = status is "Active" or "Rejected"
            ? await testBase.TryGetReviewVersionAsync(admin, project)
            : null;
        var token = testBase.AdminToken(admin);
        var request = new HttpRequestMessage(HttpMethod.Put, $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status")
        {
            Content = JsonContent.Create(new { status, reason, reviewVersion }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        this._pendingApproval = testBase.Client.SendAsync(request);
    }

    [Given("測試連線先鎖住專案 \"([^\"]*)\" 並修改用途（尚未提交）")]
    public async Task Given鎖住專案未提交(string project)
    {
        this._lockConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await this._lockConn.OpenAsync();
        this._lockTx = await this._lockConn.BeginTransactionAsync();

        var appId = testBase.Applications[project].Id;
        await using var cmd = new NpgsqlCommand(
            "update developer_applications set purpose = '鎖內修改後的用途' where id = @id",
            this._lockConn,
            this._lockTx);
        cmd.Parameters.AddWithValue("id", appId);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("管理員 \"([^\"]*)\" 使用記錄的版本非同步送出將專案 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public void When使用記錄版本非同步送出狀態變更(string admin, string project, string status, string reason)
    {
        var token = testBase.AdminToken(admin);
        var request = new HttpRequestMessage(HttpMethod.Put, $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status")
        {
            Content = JsonContent.Create(new { status, reason, reviewVersion = testBase.RecordedReviewVersion }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        this._pendingApproval = testBase.Client.SendAsync(request);
    }

    [When("管理員 \"([^\"]*)\" 使用記錄的版本非同步送出核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public void When使用記錄版本非同步送出核准欄位變更(string admin, string project)
    {
        var token = testBase.AdminToken(admin);
        var request = new HttpRequestMessage(HttpMethod.Put, $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review")
        {
            Content = JsonContent.Create(new { decision = "Approve", reviewVersion = testBase.RecordedReviewVersion }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        this._pendingApproval = testBase.Client.SendAsync(request);
    }

    [When("^等到核准請求進入等待(?:擁有者|應用)鎖後提交測試交易$")]
    public async Task When等待鎖後提交()
    {
        // 等待資料庫中出現被測試連線阻擋的查詢（核准請求正在等擁有者或應用列的鎖）
        await using var probeConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probeConn.OpenAsync();
        var blockerPid = this._lockConn!.ProcessID;
        var isBlocked = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = new NpgsqlCommand(
                "select exists(select 1 from pg_stat_activity where @blockerPid = any(pg_blocking_pids(pid)))",
                probeConn);
            cmd.Parameters.AddWithValue("blockerPid", blockerPid);
            if ((bool)(await cmd.ExecuteScalarAsync())!)
            {
                isBlocked = true;
                break;
            }

            await Task.Delay(25);
        }

        Assert.True(isBlocked, "核准請求未在預期時間內進入等待擁有者或應用鎖的狀態");

        await this._lockTx!.CommitAsync();
        var response = await this._pendingApproval!;
        var text = await response.Content.ReadAsStringAsync();

        // 記錄到 testBase 供後續 Then 斷言
        typeof(AdminApiTestBase).GetProperty(nameof(AdminApiTestBase.LastResponse))!.SetValue(testBase, response);
        typeof(AdminApiTestBase).GetProperty(nameof(AdminApiTestBase.LastBody))!
            .SetValue(testBase, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    [Then("清單中專案 \"([^\"]*)\" 的擁有者狀態應為 \"([^\"]*)\"")]
    public void Then清單擁有者狀態(string project, string expectedOwnerStatus)
    {
        var appId = testBase.Applications[project].Id;
        var item = testBase.LastBody.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == appId);
        Assert.Equal(expectedOwnerStatus, item.GetProperty("ownerStatus").GetString());
    }

    [Then("詳情的擁有者狀態應為 \"([^\"]*)\"")]
    public void Then詳情擁有者狀態(string expectedOwnerStatus) =>
        Assert.Equal(expectedOwnerStatus, testBase.LastBody.GetProperty("ownerStatus").GetString());

    [Then("錯誤類型應為 \"([^\"]*)\"")]
    public void Then錯誤類型(string expectedType) =>
        Assert.Equal(expectedType, testBase.LastBody.GetProperty("type").GetString());

    [Then("專案 \"([^\"]*)\" 的 OAuth Client 應仍維持 \"([^\"]*)\"")]
    public async Task ThenClient維持標記(string project, string marker)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var client = await clients.FindByClientIdAsync(testBase.Applications[project].ClientId);
        Assert.NotNull(client);
        var props = await clients.GetPropertiesAsync(client!);
        var propName = marker == "待審核" ? ClientProperties.PendingApproval : ClientProperties.Suspended;
        Assert.True(props.TryGetValue(propName, out var val) && val.ValueKind == JsonValueKind.True);
    }
}
