using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OAuth;

// #113：密碼到期時的授權端行為。會員以真實登入取得 Session。
[Binding]
public class PasswordExpiryAuthorizeSteps(AuthServerTestBase testBase, AuthorizeSteps authorize)
{
    private const string Password = "P@ssw0rd2026!";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";
    private const string ThirdParty = "demo-third-party-app";
    private const string ExpiredPage = "https://member.1111.com.tw/password-expired";
    private const string ErrorType = "https://auth.1111.com.tw/errors/password-expired";

    private readonly string _email = $"expiry-{Guid.NewGuid():N}@example.com";
    private readonly Dictionary<string, string> _cookies = [];
    private string _consentId = string.Empty;
    private string _authorizeQuery = string.Empty;
    private string _refreshToken = string.Empty;
    private Uri? _location;
    private JsonElement _body;

    private async Task<T> DbAsync<T>(Func<IdentityApiDbContext, Task<T>> query)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>());
    }

    private Task<Member> MemberAsync() => this.DbAsync(db => db.Members.AsNoTracking().SingleAsync(member => member.Email == this._email));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        if (this._cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", this._cookies.Select(pair => $"{pair.Key}={pair.Value}")));
        }

        var response = await testBase.Client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            foreach (var pair in values.Select(value => value.Split(';')[0].Split('=', 2)).Where(pair => pair[1].Length > 0))
            {
                this._cookies[pair[0]] = pair[1];
            }
        }

        testBase.LastResponse = response;
        this._location = response.Headers.Location;
        var text = await response.Content.ReadAsStringAsync();
        this._body = text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default;
        return response;
    }

    private Task<HttpResponseMessage> LoginAsync() =>
        this.SendAsync(HttpMethod.Post, "/api/v1/auth/login", JsonContent.Create(new { email = this._email, password = Password }));

    private async Task SecondFactorAsync(bool trustDevice)
    {
        var challenge = this._body.GetProperty("challengeToken").GetString();
        var code = TotpTestHelper.CodeAt(TotpSecret, testBase.Factory.TimeProvider.GetUtcNow());
        var response = await this.SendAsync(HttpMethod.Post, "/api/v1/auth/login/two-factor", JsonContent.Create(new { challengeToken = challenge, code, trustDevice }));
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Given("^授權會員以 \"([^\"]*)\" 登入$")]
    public async Task Given登入(string mode)
    {
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var now = testBase.Factory.TimeProvider.GetUtcNow();
            var member = new Member
            {
                Id = Guid.NewGuid(), Email = this._email, DisplayName = "授權會員", Status = MemberStatus.Active,
                SecurityStamp = Guid.NewGuid().ToString("N"), CreatedAt = now, PasswordChangedAt = now, EmailVerifiedAt = now,
            };
            member.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>().HashPassword(member, Password);
            db.Members.Add(member);
            if (mode != "密碼")
            {
                var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
                db.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = member.Id, ProtectedSecret = protector.Protect(TotpSecret), EnabledAt = now, CreatedAt = now });
            }

            await db.SaveChangesAsync();
        }

        var response = await this.LoginAsync();
        if (mode == "密碼")
        {
            Assert.Equal(200, (int)response.StatusCode);
            return;
        }

        Assert.Equal(202, (int)response.StatusCode);
        await this.SecondFactorAsync(trustDevice: mode == "信任裝置");
        if (mode == "信任裝置")
        {
            // 丟掉第二步的 Session，用信任裝置再登入一次（不需第二因子）。
            this._cookies.Remove(".AspNetCore.Cookies");
            Assert.Equal(200, (int)(await this.LoginAsync()).StatusCode);
        }
    }

    [Given("^授權會員的密碼已於 (\\d+) 天前設定$")]
    public async Task Given回填(int days) => await this.DbAsync(async db =>
    {
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._email);
        member.PasswordChangedAt = testBase.Factory.TimeProvider.GetUtcNow().AddDays(-days);
        return await db.SaveChangesAsync();
    });

    [Given("^授權會員的 Session 改為社群登入建立$")]
    public async Task Given社群Session()
    {
        var member = await this.MemberAsync();
        var rows = await this.DbAsync(db => db.Sessions.Where(session => session.MemberId == member.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.AuthMethod, SessionAuthMethods.Social)));
        Assert.Equal(1, rows);
    }

    private async Task AuthorizeAsync(string clientId, string? prompt = null, string scope = "openid profile email")
    {
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = AuthorizeSteps.RedirectUris[clientId],
            ["scope"] = scope,
            ["state"] = "state-12345",
            ["code_challenge"] = AuthorizeSteps.Challenge(),
            ["code_challenge_method"] = "S256",
            ["prompt"] = prompt,
        };
        var url = QueryHelpers.AddQueryString("/connect/authorize", query.Where(pair => pair.Value is not null));
        this._authorizeQuery = url;
        await this.SendAsync(HttpMethod.Get, url);
        authorize.Observe(this._location, AuthorizeSteps.RedirectUris[clientId]);
    }

    [When("^授權會員向 \"([^\"]*)\" 發起授權請求$")]
    public Task When授權(string clientId) => this.AuthorizeAsync(clientId);

    [When("^授權會員向 \"([^\"]*)\" 以 prompt=none 發起授權請求$")]
    public Task WhenPromptNone(string clientId) => this.AuthorizeAsync(clientId, "none");

    [Then("^重定向目標應為密碼到期頁且 returnUrl 為原授權網址$")]
    public void Then到期頁()
    {
        Assert.Equal(ExpiredPage, this._location!.GetLeftPart(UriPartial.Path));
        this.AssertReturnUrl(QueryHelpers.ParseQuery(this._location.Query)["returnUrl"].ToString());
    }

    private void AssertReturnUrl(string returnUrl)
    {
        var actual = QueryHelpers.ParseQuery(new Uri(returnUrl).Query);
        var expected = QueryHelpers.ParseQuery(this._authorizeQuery[this._authorizeQuery.IndexOf('?')..]);
        Assert.Equal("/connect/authorize", new Uri(returnUrl).AbsolutePath);
        Assert.Equal(expected["client_id"], actual["client_id"]);
        Assert.Equal(expected["state"], actual["state"]);
        Assert.Equal(expected["redirect_uri"], actual["redirect_uri"]);
    }

    [Then("^授權會員不應有任何授權紀錄$")]
    public async Task Then無授權紀錄()
    {
        var member = await this.MemberAsync();
        var subject = member.Id.ToString();
        var count = await this.DbAsync(async db => (await db.Database
            .SqlQuery<int>($"select count(*)::int as \"Value\" from openiddict_authorizations where subject = {subject}").ToListAsync()).Single());
        Assert.Equal(0, count);
    }

    [Then("^重定向網址應帶回原 state、error_uri 為密碼到期且沒有授權碼$")]
    public void ThenPromptNone結果()
    {
        var query = QueryHelpers.ParseQuery(this._location!.Query);
        Assert.Equal("state-12345", query["state"]);
        Assert.Equal(ErrorType, query["error_uri"]);
        Assert.False(query.ContainsKey("code"));
    }

    private async Task GoToConsentAsync(string scope = "openid profile email")
    {
        await this.AuthorizeAsync(ThirdParty, scope: scope);
        this._consentId = QueryHelpers.ParseQuery(this._location!.Query)["consent_id"]!;
    }

    private Task<HttpResponseMessage> DecideAsync(string decision, params string[] scopes) => this.SendAsync(
        HttpMethod.Post,
        $"/api/v1/oauth/consent/{this._consentId}",
        new FormUrlEncodedContent(scopes.Select(scope => new KeyValuePair<string, string>("scope", scope)).Prepend(new("decision", decision))));

    [Given("^授權會員已被導向第三方同意頁$")]
    public Task Given同意頁() => this.GoToConsentAsync();

    [Given("^授權會員已同意第三方應用程式$")]
    public async Task Given已同意()
    {
        await this.GoToConsentAsync();
        Assert.Equal(302, (int)(await this.DecideAsync("approve", "openid", "profile", "email")).StatusCode);
        await this.SendAsync(HttpMethod.Get, this._location!.ToString());
        Assert.Contains("code=", this._location!.Query);
    }

    [Given("^授權會員已取得第三方 Refresh Token$")]
    public async Task GivenRefresh()
    {
        await this.GoToConsentAsync("openid profile email offline_access");
        await this.DecideAsync("approve", "openid", "profile", "email", "offline_access");
        await this.SendAsync(HttpMethod.Get, this._location!.ToString());
        var code = QueryHelpers.ParseQuery(this._location!.Query)["code"].ToString();
        await this.SendAsync(HttpMethod.Post, "/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ThirdParty,
            ["code"] = code,
            ["redirect_uri"] = AuthorizeSteps.RedirectUris[ThirdParty],
            ["code_verifier"] = AuthorizeSteps.Verifier,
        }));
        this._refreshToken = this._body.GetProperty("refresh_token").GetString()!;
    }

    [When("^授權會員的第三方以 Refresh Token 換發 Token$")]
    public Task When換發() => this.SendAsync(HttpMethod.Post, "/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["grant_type"] = "refresh_token",
        ["client_id"] = ThirdParty,
        ["refresh_token"] = this._refreshToken,
    }));

    [When("^授權會員讀取同意頁內容$")]
    public Task When讀同意頁() => this.SendAsync(HttpMethod.Get, $"/api/v1/oauth/consent/{this._consentId}");

    [When("^授權會員按下 \"(approve|deny)\"$")]
    public Task When決定(string decision) => this.DecideAsync(decision, "openid", "profile");

    [Then("^授權端錯誤類型應為密碼到期且附原授權網址$")]
    public void Then授權端錯誤()
    {
        Assert.Equal(ErrorType, this._body.GetProperty("type").GetString());
        this.AssertReturnUrl(this._body.GetProperty("returnUrl").GetString()!);
    }

    [Then("^授權端應導回 Client 且 error 為 \"([^\"]*)\"$")]
    public void Then拒絕(string error)
    {
        Assert.Equal(AuthorizeSteps.RedirectUris[ThirdParty], this._location!.GetLeftPart(UriPartial.Path));
        Assert.Equal(error, QueryHelpers.ParseQuery(this._location.Query)["error"]);
    }

    [Given("^授權會員以目前密碼變更為新密碼$")]
    public async Task Given改密碼()
    {
        const string next = "N3wP@ssw0rd2026!";
        var response = await this.SendAsync(HttpMethod.Put, "/api/v1/member/password",
            JsonContent.Create(new { currentPassword = Password, newPassword = next, confirmPassword = next }));
        Assert.Equal(200, (int)response.StatusCode);
    }
}
