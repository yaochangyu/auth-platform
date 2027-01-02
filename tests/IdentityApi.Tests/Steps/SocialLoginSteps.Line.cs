using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Client;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class SocialLoginSteps
{
    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"、\"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public Task Given初始化測試伺服器並啟用三個提供者(string first, string second, string third) =>
        testBase.StartAsync(factory => factory.SocialProviders.AddRange([first, second, third]));

    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\" 且設定 \"([^\"]*)\" 為 \"([^\"]*)\"$")]
    public Task Given初始化測試伺服器並啟用提供者且設定(string provider, string key, string value) =>
        testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add(provider);
            factory.Settings[key] = value;
        });

    [Given("^假提供者改用 ES256 簽章並要求 id_token_key_type 為 JWK$")]
    public void Given假提供者改用Es256並要求Jwk()
    {
        this.Idp.UseEs256 = true;
        this.Idp.RequireIdTokenKeyTypeJwk = true;
    }

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、無 email_verified、name \"([^\"]*)\"$")]
    public void Given假提供者使用者無EmailVerified(string subject, string email, string name)
    {
        this.Idp.User = new FakeUser(subject, email, false, name, OmitEmailVerified: true);
        this._currentEmail = email;
    }

    [Given("^資料庫已存在一名 Email 已驗證 的 Active LDAP 員工會員，Email 為 \"([^\"]*)\"$")]
    public async Task Given資料庫已存在ActiveLdap員工(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var existing = await db.Members.SingleOrDefaultAsync(m => m.Email == email);
        if (existing is null)
        {
            db.Members.Add(new Member
            {
                Id = Guid.NewGuid(),
                Email = email,
                DisplayName = "LDAP 員工",
                AuthSource = AuthSources.Ldap,
                Role = MemberRoles.Employee,
                LdapEntryUuid = Guid.NewGuid(),
                PasswordHash = null,
                Status = MemberStatus.Active,
                EmailVerifiedAt = testBase.TimeProvider.GetUtcNow(),
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = testBase.TimeProvider.GetUtcNow(),
            });
            await db.SaveChangesAsync();
        }

        this._currentEmail = email;
    }

    [Given("^該 LDAP 員工已建立 Session 並記下 Session 為 \"([^\"]*)\"$")]
    public async Task GivenLdap員工建立Session(string session)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Email == this._currentEmail);
        var sessionStore = scope.ServiceProvider.GetRequiredService<SessionStore>();
        var sessionId = await sessionStore.CreateAsync(member.Id, SessionAuthMethods.Password, CancellationToken.None);
        var principal = MemberClaimsFactory.Build(member, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        var cookieOpts = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(principal, CookieAuthenticationDefaults.AuthenticationScheme);
        this._sessions[session] = $"{cookieOpts.Cookie.Name}={cookieOpts.TicketDataFormat.Protect(ticket)}";
    }

    [Then("^LINE 應以通用 OIDC 註冊，預設 Issuer 為 \"([^\"]*)\"，回呼端點為本站的 line 回呼，並要求 openid、email、profile$")]
    public void ThenLine通用Oidc註冊(string expectedIssuer)
    {
        var registration = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue.Registrations
            .Single(candidate => candidate.ProviderName == "line");
        Assert.Equal(expectedIssuer, registration.Issuer!.OriginalString);
        Assert.Equal("/api/v1/auth/external/line/callback", registration.RedirectUri!.OriginalString);
        Assert.Superset(new HashSet<string> { "openid", "email", "profile" }, registration.Scopes);
    }

    [Then("^授權網址的 client_id 應為本站在提供者註冊的 Client ID，response_type 為 \"([^\"]*)\"，scope 應只包含 \"([^\"]*)\"、\"([^\"]*)\"，且不含 \"([^\"]*)\"$")]
    public void Then授權參數降級Scope(string responseType, string scope1, string scope2, string excludedScope)
    {
        var query = this.AuthorizeQuery();
        Assert.Equal(FakeOidcProvider.ClientId, query["client_id"]);
        Assert.Equal(responseType, query["response_type"]);
        var scopes = query["scope"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, scopes.Length);
        Assert.Contains(scope1, scopes);
        Assert.Contains(scope2, scopes);
        Assert.DoesNotContain(excludedScope, scopes);
    }

    [Then("^最近一次向假提供者發出的 Token 請求應包含 \"([^\"]*)\" 為 \"([^\"]*)\"$")]
    public void ThenToken請求應包含(string key, string expectedValue)
    {
        Assert.NotEmpty(this.Idp.TokenRequests);
        var last = this.Idp.TokenRequests[^1];
        Assert.True(last.TryGetValue(key, out var actual), $"Token 請求未包含 {key}");
        Assert.Equal(expectedValue, actual);
    }

    [Then("^最近一次向假提供者發出的 Token 請求不應包含 \"([^\"]*)\"$")]
    public void ThenToken請求不應包含(string key)
    {
        Assert.NotEmpty(this.Idp.TokenRequests);
        var last = this.Idp.TokenRequests[^1];
        Assert.False(last.ContainsKey(key), $"Token 請求不應包含 {key}");
    }
}
