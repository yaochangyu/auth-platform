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
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}?fieldChangeStatus={status}", testBase.AdminToken(admin));

    [When("管理員 \"([^\"]*)\" 核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public Task When核准欄位變更(string admin, string project) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Approve" });

    [When("管理員 \"([^\"]*)\" 退件專案 \"([^\"]*)\" 的欄位變更申請，原因 \"([^\"]*)\"")]
    public Task When退件欄位變更(string admin, string project, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            testBase.AdminToken(admin),
            new { decision = "Reject", reason });

    [When("一般會員 \"([^\"]*)\" 嘗試核准專案 \"([^\"]*)\" 的欄位變更申請")]
    public Task When一般會員嘗試核准欄位變更(string member, string project)
    {
        var token = TestJwtIssuer.Create(testBase.MemberId(member).ToString(), role: "member");
        return testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/field-changes/review",
            token,
            new { decision = "Approve" });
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

    [Then("稽核紀錄應包含動作 \"([^\"]*)\"")]
    public void Then稽核紀錄應包含動作(string action)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, item => item.GetProperty("action").GetString() == action);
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
