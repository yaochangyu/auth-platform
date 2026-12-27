using System.Text.Json;
using E2E.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Reqnroll;

namespace E2E.Tests.Steps;

// 第三方後端（由測試扮演）與會員的授權流程：全程走真實 HTTP，不開回呼監聽，從 302 的 Location 取得 code。
[Binding]
public sealed class FlowSteps(E2EWorld world)
{
    private static string ScopeText(string scopes) => string.Join(' ', scopes.Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private Flow Flow => world.Flow;

    private static Dictionary<string, Microsoft.Extensions.Primitives.StringValues> Query(Uri? uri) =>
        uri is null ? [] : QueryHelpers.ParseQuery(uri.Query);

    // ---- 發起授權 ----

    private async Task StartAsync(string member, string app, string? redirectUri, string? scope)
    {
        var previous = world.Flow;
        var info = world.Apps[app];
        world.Flow = new Flow
        {
            Member = world.People[member],
            App = info,
            RedirectUri = redirectUri ?? info.RedirectUris[0],
            Scope = scope ?? string.Join(' ', info.Scopes),
            AccessToken = previous.AccessToken,
            RefreshToken = previous.RefreshToken,
        };
        var response = await world.AuthorizeAsync(
            this.Flow.Member!, info.ClientId, this.Flow.RedirectUri, this.Flow.Scope, this.Flow.Verifier, this.Flow.State);
        this.Flow.Location = response.Headers.Location;
        if (this.Flow.Location is not null && Query(this.Flow.Location).TryGetValue("consent_id", out var consentId))
        {
            this.Flow.ConsentId = consentId.ToString();
        }
    }

    [When("會員 \"([^\"]*)\" 以專案 \"([^\"]*)\" 的 Client 及合法的 PKCE 參數發起授權請求")]
    public Task When發起授權(string member, string app) => this.StartAsync(member, app, null, null);

    [When("會員 \"([^\"]*)\" 以專案 \"([^\"]*)\" 的 Client 帶回呼網址 \"([^\"]*)\" 並要求範疇 \"([^\"]*)\" 發起授權請求")]
    public Task When帶網址與範疇(string member, string app, string redirectUri, string scopes) =>
        this.StartAsync(member, app, redirectUri, ScopeText(scopes));

    [When("第三方後端 \"([^\"]*)\" 帶 PKCE 參數導向會員 \"([^\"]*)\" 至授權端點，要求範疇 \"([^\"]*)\"")]
    public Task When導向授權(string app, string member, string scopes) => this.StartAsync(member, app, null, ScopeText(scopes));

    [When("第三方後端 \"([^\"]*)\" 取得新的 Authorization Code")]
    public async Task When取得新Code(string app)
    {
        await this.StartAsync(this.Flow.Member!.Name, app, this.Flow.RedirectUri, this.Flow.Scope);
        this.Then導回帶Code();
    }

    [Then("授權請求應導向同意頁並帶有 consent_id")]
    public void Then導向同意頁()
    {
        Assert.Equal(302, (int)world.LastResponse.StatusCode);
        Assert.Equal(E2EWorld.ConsentUrl, this.Flow.Location!.GetLeftPart(UriPartial.Path));
        Assert.False(string.IsNullOrEmpty(this.Flow.ConsentId));
    }

    // ---- 同意頁 ----

    [When("會員 \"([^\"]*)\" 在同意頁看到應用程式名稱 \"([^\"]*)\" 與範疇 \"([^\"]*)\"")]
    public async Task When看同意頁(string member, string appName, string scopes)
    {
        await world.SendAsync(world.IdentityClient, HttpMethod.Get, $"/api/v1/oauth/consent/{this.Flow.ConsentId}", cookie: world.People[member].Cookie);
        Assert.Equal(200, (int)world.LastResponse.StatusCode);
        var details = world.Json();
        Assert.Equal(appName, details.GetProperty("applicationName").GetString());
        Assert.Equal(
            scopes.Split('、'),
            details.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetProperty("name").GetString()!));
    }

    [When("會員 \"([^\"]*)\" 同意授權")]
    public Task When同意(string member) => this.ConsentAsync(member, "approve", null);

    [When("會員 \"([^\"]*)\" 在同意頁只勾選範疇 \"([^\"]*)\" 並同意授權")]
    public Task When部分同意(string member, string scopes) => this.ConsentAsync(member, "approve", scopes.Split('、'));

    [When("會員 \"([^\"]*)\" 拒絕授權")]
    public Task When拒絕(string member) => this.ConsentAsync(member, "deny", null);

    private async Task ConsentAsync(string member, string decision, string[]? scopes)
    {
        var cookie = world.People[member].Cookie;
        scopes ??= this.Flow.Scope.Split(' ');
        var form = new List<KeyValuePair<string, string>> { new("decision", decision) };
        form.AddRange(scopes.Select(scope => new KeyValuePair<string, string>("scope", scope)));
        if (scopes.Contains("profile"))
        {
            form.Add(new("field", "nickname"));
        }

        if (scopes.Contains("email"))
        {
            form.Add(new("field", "email"));
        }
        var response = await world.SendAsync(world.IdentityClient, HttpMethod.Post, $"/api/v1/oauth/consent/{this.Flow.ConsentId}",
            cookie: cookie, content: new FormUrlEncodedContent(form));
        Assert.Equal(302, (int)response.StatusCode);
        this.Flow.Location = response.Headers.Location;

        if (decision == "approve")
        {
            // 同意後先回到 /connect/authorize，再由授權端點導回第三方並帶上 code。
            response = await world.SendAsync(world.IdentityClient, HttpMethod.Get, this.Flow.Location!.ToString(), cookie: cookie);
            this.Flow.Location = response.Headers.Location;
            if (Query(this.Flow.Location).TryGetValue("code", out var code))
            {
                this.Flow.Code = code.ToString();
            }
        }
    }

    // ---- 導回第三方 ----

    [Then("應導回第三方的回呼網址並帶有 Authorization Code 與原本的 state")]
    public void Then導回帶Code()
    {
        var location = this.Flow.Location;
        Assert.NotNull(location);
        Assert.Equal(this.Flow.RedirectUri, location.GetLeftPart(UriPartial.Path));
        var query = Query(location);
        Assert.False(string.IsNullOrEmpty(query["code"]), $"沒有 code：{location}");
        Assert.Equal(this.Flow.State, query["state"].ToString());
        this.Flow.Code = query["code"].ToString();
    }

    [Then("應導回第三方的回呼網址並帶有 error \"([^\"]*)\" 與原本的 state")]
    public void Then導回帶Error(string error)
    {
        var location = this.Flow.Location;
        Assert.NotNull(location);
        Assert.Equal(this.Flow.RedirectUri, location.GetLeftPart(UriPartial.Path));
        var query = Query(location);
        Assert.Equal(error, query["error"].ToString());
        Assert.Equal(this.Flow.State, query["state"].ToString());
    }

    [Then("重定向網址不應帶有 Authorization Code")]
    public void ThenNoCode() => Assert.False(Query(this.Flow.Location).ContainsKey("code"));

    [Then("重定向網址不應帶有 consent_id")]
    public void ThenNoConsentId() => Assert.False(Query(this.Flow.Location).ContainsKey("consent_id"));

    // ---- 已同意的前置條件 ----

    [Given("會員 \"([^\"]*)\" 已同意專案 \"([^\"]*)\" 取得範疇 \"([^\"]*)\"")]
    public async Task Given已同意(string member, string app, string scopes) => await this.GrantAsync(member, app, scopes, withToken: false);

    [Given("會員 \"([^\"]*)\" 已同意專案 \"([^\"]*)\" 取得範疇 \"([^\"]*)\" 並取得 Token")]
    public async Task Given已同意並取得Token(string member, string app, string scopes) => await this.GrantAsync(member, app, scopes, withToken: true);

    private async Task GrantAsync(string member, string app, string scopes, bool withToken)
    {
        await this.StartAsync(member, app, null, ScopeText(scopes));
        this.Then導向同意頁();
        await this.ConsentAsync(member, "approve", null);
        this.Then導回帶Code();

        if (withToken)
        {
            await this.ExchangeAsync(world.Apps[app].Secrets.LastOrDefault()?.Plain);
            Assert.Equal(200, (int)world.LastResponse.StatusCode);
        }
    }

    // ---- 換票 ----

    private async Task ExchangeAsync(string? secret)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = this.Flow.Code!,
            ["redirect_uri"] = this.Flow.RedirectUri,
            ["client_id"] = this.Flow.App!.ClientId,
            ["code_verifier"] = this.Flow.Verifier,
        };
        if (secret is not null)
        {
            form["client_secret"] = secret;
        }

        await world.PostTokenAsync(form);
        if (world.LastResponse.IsSuccessStatusCode)
        {
            var body = world.Json();
            this.Flow.AccessToken = body.GetProperty("access_token").GetString();
            this.Flow.RefreshToken = body.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null;
        }
    }

    [When("第三方後端 \"([^\"]*)\" 以 Authorization Code、code_verifier 與正確的 Client Secret 換票")]
    [When("第三方後端 \"([^\"]*)\" 以 Authorization Code、code_verifier 與發行的 Client Secret 換票")]
    public Task When換票(string app) => this.ExchangeAsync(world.Apps[app].Secrets.Last().Plain);

    [When("第三方後端 \"([^\"]*)\" 以 Authorization Code、code_verifier 與錯誤的 Client Secret 換票")]
    public Task When錯誤Secret換票(string app) => this.ExchangeAsync("wrong-secret-value");

    [When("第三方後端 \"([^\"]*)\" 以 Authorization Code 與 code_verifier 換票，不帶 Client Secret")]
    public Task When不帶Secret換票(string app) => this.ExchangeAsync(null);

    [Then("回應的授權範疇應包含 \"([^\"]*)\" 且不含 \"([^\"]*)\"")]
    public void Then授權範疇(string included, string excluded)
    {
        var granted = world.Json().GetProperty("scope").GetString()!.Split(' ');
        Assert.All(included.Split('、'), scope => Assert.Contains(scope, granted));
        Assert.All(excluded.Split('、'), scope => Assert.DoesNotContain(scope, granted));
    }

    [Then(@"第三方後端 ""([^""]*)"" 重新取得 Authorization Code 後以第(一|二)組 Secret 換票應回 (\d+)")]
    public async Task Then以指定Secret換票(string app, string ordinal, int status)
    {
        await this.StartAsync(this.Flow.Member!.Name, app, this.Flow.RedirectUri, this.Flow.Scope);
        this.Then導回帶Code();
        var secret = world.Apps[app].Secrets[ordinal == "一" ? 0 : 1];
        await this.ExchangeAsync(secret.Plain);
        Assert.True((int)world.LastResponse.StatusCode == status, $"預期 {status}，實際 {(int)world.LastResponse.StatusCode}：{world.LastBody}");
    }

    // ---- UserInfo ----

    [When("第三方後端 \"([^\"]*)\" 以 Access Token 呼叫 UserInfo")]
    public Task WhenUserInfo(string app) =>
        world.SendAsync(world.IdentityClient, HttpMethod.Get, "/connect/userinfo", this.Flow.AccessToken);

    [Then("第三方後端 \"([^\"]*)\" 以先前的 Access Token 呼叫 UserInfo 應回 (\\d+)")]
    public async Task Then先前Token呼叫UserInfo(string app, int status)
    {
        await this.WhenUserInfo(app);
        Assert.True((int)world.LastResponse.StatusCode == status, $"預期 {status}，實際 {(int)world.LastResponse.StatusCode}：{world.LastBody}");
    }

    [Then("UserInfo 的 email 應為 \"([^\"]*)\"")]
    public void ThenEmail(string email) => Assert.Equal(world.ResolveEmail(email), world.Json().GetProperty("email").GetString());

    [Then("UserInfo 的 email_verified 應為 true")]
    public void ThenEmailVerified() => Assert.True(world.Json().GetProperty("email_verified").GetBoolean());

    [Then("UserInfo 的 nickname 應為 \"([^\"]*)\"")]
    public void ThenNickname(string nickname) => Assert.Equal(nickname, world.Json().GetProperty("nickname").GetString());

    [Then("UserInfo 的 sub 應為會員 \"([^\"]*)\" 的識別碼")]
    public void ThenSub(string member) => Assert.Equal(world.People[member].Id.ToString(), world.Json().GetProperty("sub").GetString());

    [Then("UserInfo 應只包含欄位 \"([^\"]*)\"")]
    public void ThenFields(string fields) =>
        Assert.Equal(
            fields.Split('、').Order(),
            world.Json().EnumerateObject().Select(property => property.Name).Order());

    // ---- Refresh Token ----

    private Task RefreshAsync(string app) => world.PostTokenAsync(new Dictionary<string, string>
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = this.Flow.RefreshToken!,
        ["client_id"] = world.Apps[app].ClientId,
        ["client_secret"] = world.Apps[app].Secrets.Last().Plain,
    });

    [When("第三方後端 \"([^\"]*)\" 以 Refresh Token 續約")]
    public Task When續約(string app) => this.RefreshAsync(app);

    [Then("第三方後端 \"([^\"]*)\" 以先前的 Refresh Token 續約應回 (\\d+) 且不含 access_token")]
    public async Task Then先前RefreshToken續約(string app, int status)
    {
        Assert.False(string.IsNullOrEmpty(this.Flow.RefreshToken), "前置條件沒有取得 Refresh Token");
        await this.RefreshAsync(app);
        Assert.True((int)world.LastResponse.StatusCode == status, $"預期 {status}，實際 {(int)world.LastResponse.StatusCode}：{world.LastBody}");
        Assert.DoesNotContain("access_token", world.LastBody);
    }

    // ---- 會員中心的已連結應用程式 ----

    [When("會員 \"([^\"]*)\" 查詢會員中心的已連結應用程式清單")]
    public Task When查清單(string member) =>
        world.SendAsync(world.IdentityClient, HttpMethod.Get, "/api/v1/member/connected-apps", cookie: world.People[member].Cookie);

    [Then("清單不應包含 \"([^\"]*)\"")]
    public void Then清單不含(string appName) =>
        Assert.DoesNotContain(world.Json().GetProperty("items").EnumerateArray(), item => item.GetProperty("appName").GetString() == appName);

    [When("會員 \"([^\"]*)\" 在會員中心撤銷專案 \"([^\"]*)\" 的授權")]
    public async Task When撤銷授權(string member, string app)
    {
        var cookie = world.People[member].Cookie;
        await world.SendAsync(world.IdentityClient, HttpMethod.Get, "/api/v1/member/connected-apps", cookie: cookie);
        var item = world.Json().GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("appName").GetString() == app);
        await world.SendAsync(world.IdentityClient, HttpMethod.Delete,
            $"/api/v1/member/connected-apps/{item.GetProperty("appId").GetGuid()}", cookie: cookie);
    }
}
