using System.Text.Json;
using DeveloperApi.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ActiveMemberCountSteps(DeveloperApiTestBase testBase)
{
    private readonly Dictionary<string, string> _memberSubjects = [];

    [Given("會員 \"([^\"]*)\" 對專案 \"([^\"]*)\" 有 (\\d+) 筆(有效永久|已撤銷永久|有效臨時)授權")]
    public async Task Given會員授權(string memberName, string projectName, int count, string kind)
    {
        if (!this._memberSubjects.TryGetValue(memberName, out var subject))
        {
            this._memberSubjects[memberName] = subject = Guid.NewGuid().ToString();
        }

        var (status, type) = kind switch
        {
            "有效永久" => (Statuses.Valid, AuthorizationTypes.Permanent),
            "已撤銷永久" => (Statuses.Revoked, AuthorizationTypes.Permanent),
            "有效臨時" => (Statuses.Valid, AuthorizationTypes.AdHoc),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知授權類型"),
        };

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();

        var app = await applications.FindByClientIdAsync(testBase.ClientIds[projectName])
                  ?? throw new InvalidOperationException($"找不到 ClientId：{projectName}");
        var appId = await applications.GetIdAsync(app);

        for (var i = 0; i < count; i++)
        {
            var descriptor = new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                Subject = subject,
                Status = status,
                Type = type,
            };
            descriptor.Scopes.UnionWith(["openid", "profile"]);
            await authorizations.CreateAsync(descriptor);
        }
    }

    [When("開發者 \"([^\"]*)\" 取得自己的專案清單")]
    public Task When取得專案清單(string developer) =>
        testBase.SendAsync(HttpMethod.Get, "/api/v1/applications", testBase.TokenFor(developer));

    [Then("回應的授權會員數應為 (\\d+)")]
    public void Then回應授權會員數(int expected)
    {
        Assert.True(
            testBase.LastBody.TryGetProperty("activeMemberCount", out var prop),
            $"回應缺少 activeMemberCount 欄位：{testBase.LastBodyText}");
        Assert.Equal(expected, prop.GetInt32());
    }

    [Then("清單中專案 \"([^\"]*)\" 的授權會員數應為 (\\d+)")]
    public void Then清單中授權會員數(string projectName, int expected)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray();
        var item = items.Single(x => x.GetProperty("name").GetString() == projectName);
        Assert.True(
            item.TryGetProperty("activeMemberCount", out var prop),
            $"清單項目缺少 activeMemberCount 欄位：{item}");
        Assert.Equal(expected, prop.GetInt32());
    }
}
