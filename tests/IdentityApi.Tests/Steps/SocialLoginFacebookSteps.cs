using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class SocialLoginSteps
{
    private const string FacebookSecretLeakProbe = "fb-secret-must-not-leak-987654";

    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"，且 RequestEmail 為 (true|false)$")]
    public Task Given初始化測試伺服器並設定RequestEmail(string provider, string requestEmail) =>
        testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add(provider);
            var section = $"Social:{char.ToUpperInvariant(provider[0])}{provider[1..]}";
            factory.Settings[$"{section}:RequestEmail"] = requestEmail;
        });

    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"，且 GraphApiVersion 為 \"([^\"]*)\"$")]
    public Task Given初始化測試伺服器並設定GraphApiVersion(string provider, string version) =>
        testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add(provider);
            var section = $"Social:{char.ToUpperInvariant(provider[0])}{provider[1..]}";
            factory.Settings[$"{section}:GraphApiVersion"] = version;
            factory.FakeFacebook.GraphApiVersion = version;
        });

    [Given("^初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 \"([^\"]*)\"，且 GraphApiVersion 為 \"([^\"]*)\"$")]
    public Task Given以預設端點啟用提供者並設定版本(string provider, string version) =>
        testBase.StartAsync(factory =>
        {
            factory.DefaultEndpointProviders.Add(provider);
            var section = $"Social:{char.ToUpperInvariant(provider[0])}{provider[1..]}";
            factory.Settings[$"{section}:GraphApiVersion"] = version;
        });

    [Given("^初始化測試伺服器，並依下表設定 Facebook：$")]
    public Task Given依表設定Facebook(Table table) =>
        testBase.StartAsync(factory =>
        {
            foreach (var row in table.Rows)
            {
                var value = row["Value"] switch
                {
                    "<SECRET>" => FacebookSecretLeakProbe,
                    "\"   \"" => "   ",
                    var v => v,
                };
                factory.Settings[$"Social:Facebook:{row["Key"]}"] = value;
            }
        });

    [Given("^假 Facebook 提供者的使用者為 id \"([^\"]*)\"、email \"([^\"]*)\"、name \"([^\"]*)\"$")]
    public void Given假Facebook使用者(string id, string email, string name)
    {
        this.FacebookIdp.User = new FakeFacebookUser(id, email, name);
        this._currentEmail = email;
    }

    [Given("^假 Facebook 提供者的使用者為 id \"([^\"]*)\"、沒有 email、name \"([^\"]*)\"$")]
    public void Given假Facebook使用者無Email(string id, string name)
    {
        this.FacebookIdp.User = new FakeFacebookUser(id, null, name);
    }

    [Given("^假 Facebook 提供者的使用者為 id \"([^\"]*)\"、email \"([^\"]*)\"、沒有 name$")]
    public void Given假Facebook使用者無Name(string id, string email)
    {
        this.FacebookIdp.User = new FakeFacebookUser(id, email, null);
        this._currentEmail = email;
    }

    [Given("^假 Facebook 提供者的使用者為 id \"([^\"]*)\"、沒有 email、也沒有 name$")]
    public void Given假Facebook使用者無Email無Name(string id)
    {
        this.FacebookIdp.User = new FakeFacebookUser(id, null, null);
    }

    [Given("^假 Facebook 提供者的使用者為 id \"([^\"]*)\"、email \"([^\"]*)\"、name 為 (\\d+) 個字的字串$")]
    public void Given假Facebook使用者長Name(string id, string email, int length)
    {
        this.FacebookIdp.User = new FakeFacebookUser(id, email, new string('字', length));
        this._currentEmail = email;
    }

    [Given("^假 Facebook 提供者的錯誤狀態為 \"([^\"]*)\"$")]
    public void Given假Facebook錯誤狀態(string fault)
    {
        this.FacebookIdp.Fault = Enum.Parse<FacebookFault>(fault);
    }

    [Given("^已存在一名 Active 的 LDAP 員工會員，Email 為 \"([^\"]*)\"$")]
    public async Task Given已存在ActiveLdap員工(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "LDAP 員工",
            Status = MemberStatus.Active,
            Role = MemberRoles.Member,
            AuthSource = AuthSources.Ldap,
            LdapEntryUuid = Guid.NewGuid(),
            PasswordHash = null,
            EmailVerifiedAt = now,
            SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        this._currentEmail = email;
    }

    [Given("^以該 LDAP 員工建立已登入 Session 為 \"([^\"]*)\"$")]
    public async Task GivenLdap員工建立Session(string sessionName)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var sessionId = Guid.NewGuid();
        db.Sessions.Add(new Session
        {
            Id = sessionId,
            MemberId = member.Id,
            CreatedAt = now,
            LastSeenAt = now,
        });
        await db.SaveChangesAsync();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, member.Id.ToString()),
            new(ClaimTypes.Email, member.Email),
            new(ClaimTypes.Name, member.DisplayName),
            new("security_stamp", member.SecurityStamp),
            new("session_id", sessionId.ToString()),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), CookieAuthenticationDefaults.AuthenticationScheme);
        this._sessions[sessionName] = $"{SessionCookieName}={options.TicketDataFormat.Protect(ticket)}";
    }

    [Then("^啟動日誌應包含警告且不應包含設定的 ClientSecret$")]
    public void Then啟動日誌含警告且不洩漏密鑰()
    {
        Assert.Contains(testBase.Factory.Logs, entry => entry.Level >= LogLevel.Warning && entry.ContainsText("Facebook"));
        Assert.DoesNotContain(testBase.Factory.Logs, entry => entry.ContainsText(FacebookSecretLeakProbe));
    }

    [Then("^導向的網址應為 Facebook 預設授權端點 \"([^\"]*)\"$")]
    public void Then導向Facebook預設授權端點(string expectedPath)
    {
        var location = testBase.LastResponse!.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal(expectedPath, location!.GetLeftPart(UriPartial.Path));
    }

    [Then("^導向的網址應為假 Facebook 提供者的授權端點$")]
    public void Then導向假Facebook授權端點()
    {
        var location = testBase.LastResponse!.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal(this.FacebookIdp.AuthorizationEndpoint.GetLeftPart(UriPartial.Path), location!.GetLeftPart(UriPartial.Path));
    }

    [Then("^Facebook 授權網址的 client_id 應為本站在 Facebook 註冊的 Client ID，response_type 為 \"([^\"]*)\"，scope 應恰好包含 \"([^\"]*)\"$")]
    public void ThenFacebook授權參數(string responseType, string expectedScopesCsv)
    {
        var query = this.AuthorizeQuery();
        Assert.Equal(FakeFacebookProvider.ClientId, query["client_id"]);
        Assert.Equal(responseType, query["response_type"]);
        var expectedScopes = expectedScopesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var actualScopes = query["scope"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expectedScopes.Order(), actualScopes.Order());
    }

    [Then("^Facebook 授權網址不應包含 OIDC 參數與 scope$")]
    public void ThenFacebook授權不含Oidc()
    {
        var query = this.AuthorizeQuery();
        Assert.False(query.ContainsKey("nonce"));
        Assert.False(query.ContainsKey("code_challenge"));
        Assert.False(query.ContainsKey("code_challenge_method"));
        var actualScopes = query["scope"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.DoesNotContain("openid", actualScopes);
        Assert.DoesNotContain("profile", actualScopes);
    }

    [Then("^假 Facebook 提供者的 /me 應以 Bearer Header 呼叫、URL 不含 access_token、fields 為 \"([^\"]*)\"，且 appsecret_proof 為正確的小寫 HMAC-SHA256$")]
    public void Then驗證FacebookMe請求(string expectedFields)
    {
        Assert.Equal("Bearer", this.FacebookIdp.LastMeAuthorizationScheme);
        Assert.False(this.FacebookIdp.LastMeHadAccessTokenInQuery);
        Assert.Equal(expectedFields, this.FacebookIdp.LastMeFields);
        Assert.True(this.FacebookIdp.LastMeAppSecretProofValid);
        Assert.Matches("^[0-9a-f]{64}$", this.FacebookIdp.LastMeAppSecretProof);
    }

    [When("^以 Session \"([^\"]*)\" 嘗試發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"$")]
    public async Task When嘗試發起綁定(string session, string provider, string returnUrl)
    {
        var browser = this.FreshBrowser();
        browser.SetCookie(this._sessions[session]);
        var path = $"/api/v1/member/social-identities/{provider}/link?returnUrl={Uri.EscapeDataString(returnUrl)}";
        await testBase.RecordAsync(await browser.GetAsync(this.Client, new Uri(path, UriKind.Relative)));
    }
}
