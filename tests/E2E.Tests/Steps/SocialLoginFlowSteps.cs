using E2E.Tests.Support;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Reqnroll;

namespace E2E.Tests.Steps;

// 第三方應用程式的授權流程中，會員在登入頁選擇社群登入：假提供者扮演 Google，其餘（identity-api、資料庫）皆為真實。
[Binding]
public sealed class SocialLoginFlowSteps(E2EWorld world)
{
    private Uri? _loginReturnUrl;

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 已驗證、name \"([^\"]*)\"$")]
    public void Given假提供者的使用者(string subject, string email, string name) => world.FakeIdp.User = new FakeUser(subject, email, true, name);

    [When("^第三方後端 \"([^\"]*)\" 帶 PKCE 參數導向尚未登入的訪客至授權端點，要求範疇 \"([^\"]*)\"$")]
    public async Task When訪客導向授權(string app, string scopes)
    {
        var info = world.Apps[app];
        world.Flow = new Flow { App = info, RedirectUri = info.RedirectUris[0], Scope = string.Join(' ', scopes.Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) };
        var response = await world.AuthorizeAsync(new Person { Name = "guest", Id = Guid.Empty, Email = string.Empty }, info.ClientId, world.Flow.RedirectUri, world.Flow.Scope, world.Flow.Verifier, world.Flow.State);
        world.Flow.Location = response.Headers.Location;
    }

    [Then("授權請求應導向會員登入頁，並帶有回到授權端點的 returnUrl")]
    public void Then導向登入頁()
    {
        Assert.Equal(302, (int)world.LastResponse.StatusCode);
        Assert.Equal("https://member.1111.com.tw/login", world.Flow.Location!.GetLeftPart(UriPartial.Path));
        var returnUrl = QueryHelpers.ParseQuery(world.Flow.Location.Query)["returnUrl"].ToString();
        Assert.Contains("/connect/authorize", returnUrl);
        this._loginReturnUrl = new Uri(returnUrl);
    }

    [When("^訪客 \"([^\"]*)\" 在登入頁選擇以 \"([^\"]*)\" 社群登入，並在提供者端同意$")]
    public async Task When社群登入(string member, string provider)
    {
        var callback = await world.SocialLoginAsync(provider, this._loginReturnUrl!.ToString());
        Assert.Equal(302, (int)callback.StatusCode);
        var cookie = E2EWorld.CookiePairs(callback);
        Assert.Contains(".AspNetCore.Cookies", cookie);
        world.Flow.Location = callback.Headers.Location;
        world.Flow.Member = await world.RegisterSocialMemberAsync(member, world.FakeIdp.User.Email!, cookie);
    }

    [Then("社群登入應導回授權端點，並已發行 Session Cookie")]
    public void Then導回授權端點()
    {
        Assert.Equal(this._loginReturnUrl!.GetLeftPart(UriPartial.Path), world.Flow.Location!.GetLeftPart(UriPartial.Path));
        Assert.False(string.IsNullOrEmpty(world.Flow.Member!.Cookie));
    }

    [When("^會員 \"([^\"]*)\" 帶著登入後的 Session 回到授權端點$")]
    public async Task When回到授權端點(string member)
    {
        var response = await world.SendAsync(world.IdentityClient, HttpMethod.Get, world.Flow.Location!.PathAndQuery, cookie: world.People[member].Cookie);
        world.Flow.Location = response.Headers.Location;
        if (world.Flow.Location is not null && QueryHelpers.ParseQuery(world.Flow.Location.Query).TryGetValue("consent_id", out var consentId))
        {
            world.Flow.ConsentId = consentId.ToString();
        }
    }
}
