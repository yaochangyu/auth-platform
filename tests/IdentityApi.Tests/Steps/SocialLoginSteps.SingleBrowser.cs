using System.Net.Http.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Tests.Support;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class SocialLoginSteps
{
    [Given("^會員甲已在瀏覽器 X 以密碼登入$")]
    public async Task Given甲以密碼登入()
    {
        const string password = "P@ssw0rd2026!";
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, $"browser-{Guid.NewGuid():N}@example.com", MemberStatus.Active, password);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new LoginRequest(member.Email, password, null)) };
        using var response = await this._main.SendAsync(this.Client, request);
        Assert.Equal(200, (int)response.StatusCode);
        BrowserSessions.Remember(scenarioContext, "X", testBase.Factory, SessionCookieOf(response)!);
    }

    [When("^瀏覽器 X 以 \"([^\"]*)\" 社群登入並在提供者端同意$")]
    public Task When瀏覽器X社群登入(string provider) => this.LoginAsync(this._main, provider, null);
}
