using System.Text.Json;
using E2E.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Reqnroll;

namespace E2E.Tests.Steps;

[Binding]
public sealed class FirstAdminSteps(E2EWorld world)
{
    [Given("在沒有任何管理員的獨立資料庫上初始化 E2E 測試環境")]
    public async Task Given獨立資料庫() => world.Start(await TestRunHooks.CreateIsolatedDatabaseAsync());

    [Given("以啟動權杖建立第一位管理員 \"(.*)\" 並登入會員中心")]
    public async Task Given建立管理員(string name)
    {
        await world.BootstrapAdminAsync(name);
        await world.LoginAsync(world.People[name]);
    }

    [Then("該 Access Token 的 role 應為 \"(.*)\"")]
    public void ThenRole(string role)
    {
        var token = world.Json().GetProperty("access_token").GetString()!;
        var payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(token.Split('.')[1])).RootElement;
        Assert.Equal(role, payload.GetProperty("role").GetString());
    }
}
