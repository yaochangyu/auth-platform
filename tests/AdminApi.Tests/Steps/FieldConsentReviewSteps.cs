extern alias identity;

using AdminApi.Entities;
using AdminApi.Infrastructure;
using AdminApi.Tests.Support;
using AuthShared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace AdminApi.Tests.Steps;

[Binding]
public class FieldConsentReviewSteps(AdminApiTestBase testBase)
{
    private const string ApplicationsUrl = "/api/v1/admin/applications";

    [Given("存在一般會員 \"([^\"]*)\"")]
    public void Given存在一般會員(string member) =>
        testBase.EnsureMember(member, identity::IdentityApi.Entities.MemberStatus.Active);

    [Given("專案 \"([^\"]*)\" 具有 \"([^\"]*)\" 階段的欄位設定：")]
    public async Task Given專案欄位設定(string project, string stage, Table table)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        foreach (var row in table.Rows)
        {
            dbContext.ApplicationFieldConsents.Add(new ManagedApplicationFieldConsent
            {
                Id = Guid.NewGuid(),
                ApplicationId = appId,
                Stage = stage,
                Field = row["field"],
                Required = bool.Parse(row["required"]),
                Purpose = row["purpose"],
            });
        }

        await dbContext.SaveChangesAsync();
    }

    [Given("專案 \"([^\"]*)\" 的欄位變更狀態為 \"([^\"]*)\"")]
    public async Task Given欄位變更狀態為(string project, string status)
    {
        var parsed = Enum.Parse<FieldChangeStatus>(status);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        await dbContext.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.FieldChangeStatus, parsed));
    }

    [When("管理員 \"([^\"]*)\" 查詢欄位變更狀態為 \"([^\"]*)\" 的應用程式")]
    public Task When依欄位變更狀態查詢(string admin, string status) =>
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}?pageSize=100&fieldChangeStatus={status}", testBase.AdminToken(admin));

    [When("管理員 \"([^\"]*)\" 核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public async Task When核准欄位變更(string admin, string project)
    {
        var reviewVersion = await testBase.TryGetReviewVersionAsync(admin, project);
        await testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Approve", reviewVersion });
    }

    [When("推進時間並由管理員 \"([^\"]*)\" 核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public Task When推進時間並核准欄位變更(string admin, string project)
    {
        testBase.Factory.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        return this.When核准欄位變更(admin, project);
    }

    [Then("專案 \"([^\"]*)\" 生效中欄位 \"([^\"]*)\" 的 added_at 應為 null")]
    public async Task Then生效中欄位AddedAt為Null(string project, string field)
    {
        var addedAt = await this.QueryApprovedAddedAtAsync(project, field);
        Assert.Null(addedAt);
    }

    [Then("專案 \"([^\"]*)\" 生效中欄位 \"([^\"]*)\" 的 added_at 應不為 null")]
    public async Task Then生效中欄位AddedAt不為Null(string project, string field)
    {
        var addedAt = await this.QueryApprovedAddedAtAsync(project, field);
        Assert.NotNull(addedAt);
    }

    private async Task<DateTimeOffset?> QueryApprovedAddedAtAsync(string project, string field)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        return await dbContext.Database
            .SqlQuery<DateTimeOffset?>($"select added_at as \"Value\" from developer_application_field_consents where application_id = {appId} and stage = 'approved' and field = {field}")
            .SingleAsync();
    }

    [When("管理員 \"([^\"]*)\" 退件專案 \"([^\"]*)\" 的欄位變更申請，原因 \"([^\"]*)\"")]
    public async Task When退件欄位變更(string admin, string project, string reason)
    {
        var reviewVersion = await testBase.TryGetReviewVersionAsync(admin, project);
        await testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Reject", reason, reviewVersion });
    }

    [When("管理員 \"([^\"]*)\" 以純空白原因退件專案 \"([^\"]*)\" 的欄位變更申請")]
    public Task When以純空白原因退件欄位變更(string admin, string project) =>
        this.When退件欄位變更(admin, project, "   ");

    [When("一般會員 \"([^\"]*)\" 嘗試核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public async Task When一般會員嘗試核准欄位變更(string member, string project)
    {
        var reviewVersion = await testBase.TryGetReviewVersionAsync("Root", project);
        var token = TestJwtIssuer.Create(testBase.MemberId(member).ToString(), role: "member");
        await testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            token,
            new { decision = "Approve", reviewVersion });
    }

    [When("開發者重送專案 \"([^\"]*)\" 的欄位變更申請：")]
    public async Task When開發者重送欄位變更(string project, Table table)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StagePending)
            .ExecuteDeleteAsync();

        foreach (var row in table.Rows)
        {
            dbContext.ApplicationFieldConsents.Add(new ManagedApplicationFieldConsent
            {
                Id = Guid.NewGuid(),
                ApplicationId = appId,
                Stage = MemberConsentFields.StagePending,
                Field = row["field"],
                Required = bool.Parse(row["required"]),
                Purpose = row["purpose"],
            });
        }

        await dbContext.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.FieldChangeStatus, FieldChangeStatus.PendingReview)
                .SetProperty(a => a.FieldChangeReviewComment, (string?)null)
                .SetProperty(a => a.UpdatedAt, testBase.Factory.TimeProvider.GetUtcNow()));
        await dbContext.SaveChangesAsync();
    }

    [When("管理員 \"([^\"]*)\" 使用(?:先前)?記錄的版本核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public Task When使用記錄版本核准欄位變更(string admin, string project) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Approve", reviewVersion = testBase.RecordedReviewVersion });

    [When("管理員 \"([^\"]*)\" 使用(?:先前)?記錄的版本退件專案 \"([^\"]*)\" 的欄位變更申請，原因 \"([^\"]*)\"")]
    public Task When使用記錄版本退件欄位變更(string admin, string project, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Reject", reason, reviewVersion = testBase.RecordedReviewVersion });

    [When("管理員 \"([^\"]*)\" 送出版本為 \"([^\"]*)\" 的欄位變更 \"([^\"]*)\" 請求給專案 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public Task When送出指定版本的欄位變更請求(string admin, string version, string decision, string project, string reason)
    {
        var url = $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review";
        var token = testBase.AdminToken(admin);
        var reasonVal = reason.Length == 0 ? null : reason;
        return version == "<省略>"
            ? testBase.SendAsync(HttpMethod.Put, url, token, new { decision, reason = reasonVal })
            : testBase.SendAsync(HttpMethod.Put, url, token, new { decision, reason = reasonVal, reviewVersion = version });
    }

    [When("開發者移除專案 \"([^\"]*)\" 生效中的欄位 \"([^\"]*)\"")]
    public async Task When開發者移除生效中欄位(string project, string field)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StageApproved && c.Field == field)
            .ExecuteDeleteAsync();
    }

    [Then("回應的欄位變更審核版本識別應等於再次查詢詳情的版本識別")]
    public async Task Then欄位變更審核回應版本等於詳情()
    {
        var returned = testBase.LastBody.GetProperty("reviewVersion").GetString();
        Assert.False(string.IsNullOrWhiteSpace(returned));
        var appId = testBase.LastBody.GetProperty("id").GetGuid();
        var project = testBase.Applications.Single(kv => kv.Value.Id == appId).Key;
        var fetched = await testBase.TryGetReviewVersionAsync("Root", project);
        Assert.Equal(fetched, returned);
    }

    [When("管理員 \"([^\"]*)\" 送出未帶版本的欄位變更 \"([^\"]*)\" 請求給專案 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public Task When送出未帶版本的欄位變更請求(string admin, string decision, string project, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision, reason = reason.Length == 0 ? null : reason });

    [Then("欄位變更清單應包含專案 \"([^\"]*)\" 且不包含專案 \"([^\"]*)\"，且皆為 \"([^\"]*)\"")]
    public void Then欄位變更清單應包含且不包含(string included, string excluded, string expectedStatus)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray().ToList();
        var ids = items.Select(item => item.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Contains(testBase.Applications[included].Id, ids);
        Assert.DoesNotContain(testBase.Applications[excluded].Id, ids);
        Assert.All(items, item =>
            Assert.Equal(expectedStatus, item.GetProperty("fieldChangeStatus").GetString()));
    }

    [Then("詳情的欄位變更狀態應為 \"([^\"]*)\"")]
    public void Then詳情欄位變更狀態應為(string expected)
    {
        Assert.True(testBase.LastBody.TryGetProperty("fieldChangeStatus", out var prop), "回應缺少 fieldChangeStatus");
        Assert.Equal(expected, prop.GetString());
    }

    [Then("詳情的欄位變更退件原因應為 \"([^\"]*)\"")]
    public void Then詳情欄位變更退件原因應為(string expected)
    {
        Assert.True(testBase.LastBody.TryGetProperty("fieldChangeReviewComment", out var prop), "回應缺少 fieldChangeReviewComment");
        Assert.Equal(expected, prop.GetString());
    }

    [Then("詳情的欄位變更退件原因應為 null")]
    public void Then詳情欄位變更退件原因應為Null()
    {
        Assert.True(testBase.LastBody.TryGetProperty("fieldChangeReviewComment", out var prop), "回應缺少 fieldChangeReviewComment");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, prop.ValueKind);
    }

    [Then("^詳情的(生效中|待審)欄位應有 (\\d+) 筆$")]
    public void Then詳情欄位數量應為(string stage, int count)
    {
        var propName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propName, out var prop), $"回應缺少 {propName}");
        Assert.Equal(count, prop.GetArrayLength());
    }

    [Then("^詳情的(生效中|待審)欄位應包含：$")]
    public void Then詳情欄位內容應包含(string stage, Table table)
    {
        var propName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propName, out var prop), $"回應缺少 {propName}");
        AssertFieldItemsMatch(prop, table);
    }

    [Then("^檢視專案 \"([^\"]*)\" 的(生效中|待審)欄位應包含：$")]
    public async Task Then檢視專案欄位應包含(string project, string stage, Table table)
    {
        await testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{testBase.Applications[project].Id}", testBase.AdminToken("Root"));
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        var propName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propName, out var prop), $"回應缺少 {propName}");
        AssertFieldItemsMatch(prop, table);
    }

    [Then("^檢視專案 \"([^\"]*)\" 的(生效中|待審)欄位應有 (\\d+) 筆$")]
    public async Task Then檢視專案欄位數量應為(string project, string stage, int count)
    {
        await testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{testBase.Applications[project].Id}", testBase.AdminToken("Root"));
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        var propName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propName, out var prop), $"回應缺少 {propName}");
        Assert.Equal(count, prop.GetArrayLength());
    }

    [Then("最新稽核紀錄應為管理員 \"([^\"]*)\" 對專案 \"([^\"]*)\" 執行 \"([^\"]*)\"，且包含變更前後內容")]
    public void Then最新稽核紀錄應包含變更前後內容(string admin, string project, string action) =>
        this.AssertLatestAuditLog(admin, project, action, expectedReason: null);

    [Then("最新稽核紀錄應為管理員 \"([^\"]*)\" 對專案 \"([^\"]*)\" 執行 \"([^\"]*)\"，且原因為 \"([^\"]*)\"")]
    public void Then最新稽核紀錄應包含原因(string admin, string project, string action, string reason) =>
        this.AssertLatestAuditLog(admin, project, action, expectedReason: reason);

    private void AssertLatestAuditLog(string admin, string project, string action, string? expectedReason)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(items);
        var latest = items[0];
        Assert.Equal(action, latest.GetProperty("action").GetString());
        Assert.Equal(testBase.MemberId(admin), latest.GetProperty("actorMemberId").GetGuid());
        Assert.Equal("application", latest.GetProperty("targetType").GetString());
        Assert.Equal(testBase.Applications[project].Id.ToString(), latest.GetProperty("targetId").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, latest.GetProperty("before").ValueKind);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, latest.GetProperty("after").ValueKind);
        if (expectedReason is not null)
        {
            Assert.Equal(expectedReason, latest.GetProperty("details").GetProperty("reason").GetString());
        }
    }

    private static void AssertFieldItemsMatch(System.Text.Json.JsonElement arrayProp, Table table)
    {
        var actual = arrayProp.EnumerateArray()
            .Select(e => (
                Field: e.GetProperty("field").GetString()!,
                Required: e.GetProperty("required").GetBoolean(),
                Purpose: e.GetProperty("purpose").GetString()!))
            .ToList();

        Assert.Equal(table.Rows.Count, actual.Count);
        foreach (var row in table.Rows)
        {
            var expectedField = row["field"];
            var expectedRequired = bool.Parse(row["required"]);
            var expectedPurpose = row["purpose"];
            Assert.Contains(actual, item =>
                item.Field == expectedField &&
                item.Required == expectedRequired &&
                item.Purpose == expectedPurpose);
        }
    }
}
