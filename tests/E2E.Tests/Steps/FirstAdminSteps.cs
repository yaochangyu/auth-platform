using System.Net;
using System.Text.Json;
using E2E.Tests.Support;
using IdentityApi.Tests.Support;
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

    [Given("會員 \"(.*)\" 在會員中心啟用 Authenticator")]
    public async Task Given啟用Authenticator(string name)
    {
        var person = world.People[name];
        var setup = await world.SendAsync(world.IdentityClient, HttpMethod.Post, "/api/v1/member/two-factor/totp/setup",
            cookie: person.Cookie, json: new { currentPassword = person.Password });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var code = TotpTestHelper.CodeAt(world.Json().GetProperty("secret").GetString()!, world.Time.GetUtcNow());
        var enable = await world.SendAsync(world.IdentityClient, HttpMethod.Post, "/api/v1/member/two-factor/totp/enable",
            cookie: person.Cookie, json: new { code });
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
    }

    [Then("該 Access Token 的 role 應為 \"(.*)\"")]
    public void ThenRole(string role)
    {
        var token = world.Json().GetProperty("access_token").GetString()!;
        var payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(token.Split('.')[1])).RootElement;
        Assert.Equal(role, payload.GetProperty("role").GetString());
    }
}
