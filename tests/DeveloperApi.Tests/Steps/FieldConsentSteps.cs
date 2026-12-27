using System.Text.Json;
using AuthShared;
using DeveloperApi.Entities;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class FieldConsentSteps(DeveloperApiTestBase testBase)
{
    private DateTimeOffset _recordedAddedAt;

    [Given("專案 \"([^\"]*)\" 的欄位申請已核准上線且已記錄既有 added_at")]
    public async Task Given欄位申請已核准上線且記錄AddedAt(string name)
    {
        await this.Given欄位申請已核准上線(name);
        this._recordedAddedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Database.ExecuteSqlAsync(
            $"update developer_application_field_consents set added_at = {this._recordedAddedAt} where application_id = {id} and stage = 'approved'");
    }

    [Then("專案 \"([^\"]*)\" 生效中欄位 \"([^\"]*)\" 的 added_at 應維持原值")]
    public async Task Then生效中欄位AddedAt維持原值(string name, string field)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        var actual = await dbContext.Database
            .SqlQuery<DateTimeOffset?>($"select added_at as \"Value\" from developer_application_field_consents where application_id = {id} and stage = 'approved' and field = {field}")
            .SingleAsync();
        Assert.Equal(this._recordedAddedAt, actual);
    }

    [When("開發者 \"([^\"]*)\" 送出含欄位授權的申請單，名稱 \"([^\"]*)\"，欄位為：")]
    public Task When送出含欄位申請單(string developer, string name, Table table)
    {
        var fieldConsents = ParseFieldConsents(table);
        return this.CreateWithFieldsAsync(developer, name, fieldConsents);
    }

    [When("開發者 \"([^\"]*)\" 送出含單一欄位授權的申請單，名稱 \"([^\"]*)\"，欄位 \"([^\"]*)\"、必要 \"([^\"]*)\"、目的 \"([^\"]*)\"")]
    public Task When送出含單一欄位申請單(string developer, string name, string field, string required, string purpose)
    {
        var fieldConsents = new[]
        {
            new { field, required = bool.Parse(required), purpose },
        };
        return this.CreateWithFieldsAsync(developer, name, fieldConsents);
    }

    [When("開發者 \"([^\"]*)\" 送出含超長目的（(\\d+) 字）的申請單，名稱 \"([^\"]*)\"，欄位 \"([^\"]*)\"")]
    public Task When送出含超長目的申請單(string developer, int length, string name, string field)
    {
        var fieldConsents = new[]
        {
            new { field, required = true, purpose = new string('用', length) },
        };
        return this.CreateWithFieldsAsync(developer, name, fieldConsents);
    }

    [When("開發者 \"([^\"]*)\" 送出含 null 元素的欄位授權申請單")]
    public Task When送出含Null元素申請單(string developer) =>
        this.CreateWithFieldsAsync(developer, "Null元素應用", new object?[] { null });

    [Given("開發者 \"([^\"]*)\" 已建立含欄位授權的專案 \"([^\"]*)\"，欄位為：")]
    public async Task Given已建立含欄位專案(string developer, string name, Table table)
    {
        var fieldConsents = ParseFieldConsents(table);
        await this.CreateWithFieldsAsync(developer, name, fieldConsents);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
        testBase.ApplicationIds[name] = testBase.LastBody.GetProperty("id").GetGuid();
        testBase.ClientIds[name] = testBase.LastBody.GetProperty("clientId").GetString()!;
        testBase.Factory.TimeProvider.Advance(TimeSpan.FromSeconds(1));
    }

    [Given("專案 \"([^\"]*)\" 的狀態為 \"([^\"]*)\"")]
    public async Task Given專案狀態為(string name, string status)
    {
        var parsed = Enum.Parse<ApplicationStatus>(status);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(app => app.Status, parsed));
    }

    [Given("專案 \"([^\"]*)\" 的欄位申請已核准上線")]
    public async Task Given欄位申請已核准上線(string name)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(app => app.Status, ApplicationStatus.Active)
                .SetProperty(app => app.FieldChangeStatus, FieldChangeStatus.None));

        var pending = await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == id && c.Stage == MemberConsentFields.StagePending)
            .ToListAsync();
        foreach (var item in pending)
        {
            item.Stage = MemberConsentFields.StageApproved;
        }

        await dbContext.SaveChangesAsync();

        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await clients.FindByClientIdAsync(testBase.ClientIds[name]) is { } client)
        {
            var descriptor = new OpenIddictApplicationDescriptor();
            await clients.PopulateAsync(descriptor, client);
            descriptor.Properties.Remove(ClientProperties.PendingApproval);
            await clients.UpdateAsync(client, descriptor);
        }
    }

    [Given("專案 \"([^\"]*)\" 的欄位變更已被退件，原因 \"([^\"]*)\"")]
    [When("管理員退件專案 \"([^\"]*)\" 的欄位變更，原因 \"([^\"]*)\"")]
    public async Task Given欄位變更已被退件(string name, string reason)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(app => app.FieldChangeStatus, FieldChangeStatus.Rejected)
                .SetProperty(app => app.FieldChangeReviewComment, reason));
    }

    [When("管理員核准專案 \"([^\"]*)\" 的欄位變更")]
    public async Task When管理員核准欄位變更(string name)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == id && c.Stage == MemberConsentFields.StageApproved)
            .ExecuteDeleteAsync();
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == id && c.Stage == MemberConsentFields.StagePending)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Stage, MemberConsentFields.StageApproved));
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(app => app.FieldChangeStatus, FieldChangeStatus.None)
                .SetProperty(app => app.FieldChangeReviewComment, (string?)null));
    }

    [When("開發者 \"([^\"]*)\" 重新送審專案 \"([^\"]*)\" 並更新欄位為：")]
    public Task When重新送審並更新欄位(string developer, string project, Table table)
    {
        var fieldConsents = ParseFieldConsents(table);
        return testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/resubmit",
            testBase.TokenFor(developer),
            new
            {
                name = project,
                description = "重送簡介",
                contactEmail = "dev@example.com",
                purpose = "重送用途說明",
                oauthClient = new
                {
                    clientType = "Confidential",
                    redirectUris = new[] { "https://app.example.com/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid", "profile" },
                },
                fieldConsents,
            });
    }

    [When("開發者 \"([^\"]*)\" 更新已上線專案 \"([^\"]*)\" 的欄位設定為：")]
    public Task When更新已上線欄位設定(string developer, string project, Table table)
    {
        var fieldConsents = ParseFieldConsents(table);
        return testBase.SendAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/field-consents",
            testBase.TokenFor(developer),
            new { fieldConsents });
    }

    [When("開發者 \"([^\"]*)\" 清空已上線專案 \"([^\"]*)\" 的全部欄位設定")]
    public Task When清空已上線欄位設定(string developer, string project) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/field-consents",
            testBase.TokenFor(developer),
            new { fieldConsents = Array.Empty<object>() });

    [Then("回應的欄位變更狀態應為 \"([^\"]*)\"")]
    public void Then欄位變更狀態應為(string expected)
    {
        Assert.True(testBase.LastBody.TryGetProperty("fieldChangeStatus", out var prop), $"回應缺少 fieldChangeStatus：{testBase.LastBodyText}");
        Assert.Equal(expected, prop.GetString());
    }

    [Then("回應的欄位變更退件原因應為 null")]
    public void Then欄位變更退件原因應為Null()
    {
        Assert.True(testBase.LastBody.TryGetProperty("fieldChangeReviewComment", out var prop), $"回應缺少 fieldChangeReviewComment：{testBase.LastBodyText}");
        Assert.Equal(JsonValueKind.Null, prop.ValueKind);
    }

    [Then("^回應的(生效中|待審)欄位應有 (\\d+) 筆$")]
    public void Then欄位數量應為(string stage, int count)
    {
        var propertyName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propertyName, out var prop), $"回應缺少 {propertyName}：{testBase.LastBodyText}");
        Assert.Equal(count, prop.GetArrayLength());
    }

    [Then("^回應的(生效中|待審)欄位應包含：$")]
    public void Then欄位內容應包含(string stage, Table table)
    {
        var propertyName = stage == "生效中" ? "approvedFieldConsents" : "pendingFieldConsents";
        Assert.True(testBase.LastBody.TryGetProperty(propertyName, out var prop), $"回應缺少 {propertyName}：{testBase.LastBodyText}");

        var actual = prop.EnumerateArray()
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

    private Task CreateWithFieldsAsync(string developer, string name, object fieldConsents) =>
        testBase.SendAsync(
            HttpMethod.Post,
            "/api/v1/applications",
            testBase.TokenFor(developer),
            new
            {
                name,
                description = "測試用簡介",
                contactEmail = "dev@example.com",
                purpose = "串接會員資料授權測試",
                oauthClient = new
                {
                    clientType = "Confidential",
                    redirectUris = new[] { "https://app.example.com/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid", "profile" },
                },
                fieldConsents,
            });

    private static object[] ParseFieldConsents(Table table) =>
        table.Rows.Select(row => new
        {
            field = row["field"],
            required = bool.Parse(row["required"]),
            purpose = row["purpose"],
        }).ToArray();
}
