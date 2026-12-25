using System.Globalization;
using IdentityApi.Tests.Support;
using Microsoft.IdentityModel.JsonWebTokens;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OAuth;

// ADR 0018：第三方 Token 綁定登入 Session。
[Binding]
public class SessionBindingSteps(AuthServerTestBase testBase, AuthorizeSteps authorize, TokenSteps token)
{
    [Given("會員登出目前的 Session")]
    public async Task Given登出目前Session()
    {
        using var response = await this.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", authorize.Cookie!);
        Assert.True(response.IsSuccessStatusCode, $"登出失敗：{(int)response.StatusCode}");
    }

    [Given("會員從另一台裝置的裝置清單登出授權時的 Session")]
    public async Task Given從裝置清單登出()
    {
        var otherCookie = await authorize.CreateSessionCookieWithoutSwitchingAsync();
        using var response = await this.SendAsync(HttpMethod.Delete, $"/api/v1/member/sessions/{authorize.SessionId}", otherCookie);
        Assert.Equal(204, (int)response.StatusCode);
    }

    [Given("授權伺服器時間經過 (\\d+) 天")]
    public void Given授權伺服器時間經過(int days) => testBase.Factory.TimeProvider.Advance(TimeSpan.FromDays(days));

    [When("以 Client \"(.*)\" 發起相同範疇的授權請求")]
    public Task When相同範疇授權(string clientId) => authorize.AuthorizeAsync(
        clientId, AuthorizeSteps.Challenge(), "S256", AuthorizeSteps.RedirectUriOf(clientId), scope: "openid profile email offline_access");

    [When("會員以目前的 Session Cookie 呼叫會員中心 API")]
    public async Task When以目前Cookie呼叫會員API() =>
        testBase.LastResponse = await this.SendAsync(HttpMethod.Get, "/api/v1/member/profile", authorize.Cookie!);

    [Then("回應應重發 Session Cookie，到期時間為目前時間加 (\\d+) 天")]
    public void Then重發Cookie(int days) => SessionCookieAssert.ExpiresIn(testBase, days);

    [Given("已持有 Client \"(.*)\" 升版前簽發、不含 sid 的 Refresh Token")]
    public async Task Given升版前的Token(string clientId)
    {
        await token.Given取得Code(clientId);
        testBase.Factory.StripSessionClaim = true;
        await token.When正確兌換(clientId);
        testBase.Factory.StripSessionClaim = false;
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        Assert.False(new JsonWebToken(token.AccessToken).TryGetPayloadValue<object>("sid", out _));
    }

    [When("會員重新授權 Client \"(.*)\" 並兌換 Token")]
    [Given("會員重新授權 Client \"(.*)\" 並兌換 Token")]
    public async Task When重新授權(string clientId)
    {
        await token.Given取得Code(clientId);
        await token.When正確兌換(clientId);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string cookie)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", cookie);
        return await testBase.Client.SendAsync(request);
    }
}

public static class SessionCookieAssert
{
    public static void ExpiresIn(AuthServerTestBase testBase, int days)
    {
        Assert.True(testBase.LastResponse!.Headers.TryGetValues("Set-Cookie", out var values), "回應沒有 Set-Cookie");
        var header = values!.First(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
        var expires = header.Split(';').Select(part => part.Trim())
            .First(part => part.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var expected = testBase.Factory.TimeProvider.GetUtcNow() + TimeSpan.FromDays(days);
        Assert.InRange((DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture) - expected).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }
}
