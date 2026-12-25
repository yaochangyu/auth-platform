using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Steps.LdapLogin;
using IdentityApi.Tests.Steps.OAuth;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 規格 openldap-integration.md §5.2。「瀏覽器」是一個只放 Session Cookie 的容器。
[Binding]
public class SingleBrowserSteps(AuthServerTestBase testBase, AuthorizeSteps authorize, ConsentSteps consent, TokenSteps token, ScenarioContext scenarioContext)
{
    private const string Password = "P@ssw0rd2026!";
    private const string NewPassword = "N3w-P@ssw0rd2026!";
    private const string TotpSecret = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";
    private const string CookieName = ".AspNetCore.Cookies";
    private const string ThirdParty = "demo-third-party-app";
    private const string FirstParty = "member-web-spa";

    private readonly Dictionary<string, string> _browsers = [];
    private readonly Dictionary<string, Member> _members = [];
    private JsonElement _body;
    private string _thirdPartyAccessToken = string.Empty;
    private string _thirdPartyRefreshToken = string.Empty;
    private string _firstPartyRefreshToken = string.Empty;

    [Given("會員甲已在瀏覽器 X 登入")]
    public Task Given甲登入X() => this.LoginSuccessfullyAsync("甲", "X");

    [Given("會員甲另在瀏覽器 Y 登入")]
    public Task Given甲登入Y() => this.LoginSuccessfullyAsync("甲", "Y");

    [When("會員甲在瀏覽器 X 以密碼登入")]
    public Task When甲重新登入() => this.LoginSuccessfullyAsync("甲", "X");

    [Given("會員乙在瀏覽器 X 以密碼登入")]
    [When("會員乙在瀏覽器 X 以密碼登入")]
    public Task When乙登入() => this.LoginAsync("乙", "X", Password);

    [When("會員乙在瀏覽器 X 以錯誤密碼登入")]
    public Task When乙錯誤密碼() => this.LoginAsync("乙", "X", "Wrong-P@ssw0rd!");

    [Given("會員乙為一般會員")]
    public async Task Given乙一般會員() => await this.MemberAsync("乙");

    [Given("會員乙已啟用二階段驗證")]
    public async Task Given乙啟用2Fa()
    {
        var member = await this.MemberAsync("乙");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        db.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = member.Id, ProtectedSecret = protector.Protect(TotpSecret), EnabledAt = now, CreatedAt = now });
        await db.SaveChangesAsync();
    }

    [Given("會員乙密碼已到期")]
    public async Task Given乙密碼到期()
    {
        var member = await this.MemberAsync("乙");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var changedAt = testBase.Factory.TimeProvider.GetUtcNow().AddDays(-181);
        await db.Members.Where(candidate => candidate.Id == member.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.PasswordChangedAt, changedAt));
    }

    [When("會員乙在瀏覽器 X 完成第二因子驗證")]
    public Task When完成第二因子() => this.PostAsync("X", "/api/v1/auth/login/two-factor", new
    {
        challengeToken = this._body.GetProperty("challengeToken").GetString(),
        code = TotpTestHelper.CodeAt(TotpSecret, testBase.Factory.TimeProvider.GetUtcNow()),
    });

    [When("會員乙在瀏覽器 X 完成到期密碼變更")]
    public Task When完成到期變更() => this.PostAsync("X", "/api/v1/auth/expired-password", new
    {
        changeToken = this._body.GetProperty("changeToken").GetString(),
        newPassword = NewPassword,
        confirmPassword = NewPassword,
    });

    [Given("會員甲已授權第三方應用程式並取得 Token")]
    public async Task Given甲授權第三方()
    {
        authorize.UseCookie(this._browsers["X"]);
        await consent.ApproveAndGetCodeAsync();
        await token.When正確兌換(ThirdParty);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        this._thirdPartyAccessToken = token.AccessToken;
        this._thirdPartyRefreshToken = token.CurrentRefreshToken;
    }

    [Given("會員甲已授權第一方應用程式並取得 Token")]
    public async Task Given甲授權第一方()
    {
        authorize.UseCookie(this._browsers["X"]);
        await token.Given兌換取得Token(FirstParty);
        this._firstPartyRefreshToken = token.CurrentRefreshToken;
    }

    [Then("會員甲的第三方與第一方 Refresh Token 續約皆應回 400 \"invalid_grant\"")]
    public async Task Then兩者續約失敗()
    {
        foreach (var (clientId, refreshToken) in new[] { (ThirdParty, this._thirdPartyRefreshToken), (FirstParty, this._firstPartyRefreshToken) })
        {
            await this.RefreshAsync(clientId, refreshToken);
            Assert.Equal(400, (int)testBase.LastResponse!.StatusCode);
            token.ThenError("invalid_grant");
        }
    }

    [Given("會員甲的第三方以 Refresh Token 續約")]
    [Then("會員甲的第三方 Refresh Token 續約應回 200")]
    public async Task Then第三方續約成功()
    {
        await this.RefreshAsync(ThirdParty, this._thirdPartyRefreshToken);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        this._thirdPartyRefreshToken = token.CurrentRefreshToken;
    }

    [Then("會員甲的第三方 Access Token 呼叫 UserInfo 應回 401")]
    public async Task ThenUserInfo401()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/connect/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this._thirdPartyAccessToken);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(401, (int)response.StatusCode);
    }

    [Given("瀏覽器 X 的 Session Cookie 已過期而不再送出")]
    public void GivenCookie過期() => this._browsers.Remove("X");

    [Then("^會員(.)應有 (\\d+) 筆有效 Session$")]
    public async Task Then有效Session數(string name, int count)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sessions where member_id = @id and revoked_at is null";
        command.Parameters.AddWithValue("id", this._members[name].Id);
        Assert.Equal(count, Convert.ToInt32(await command.ExecuteScalarAsync()));
    }

    [Then("Session Cookie 的到期時間應為登入後 (\\d+) 天")]
    public void ThenCookie到期(int days) => SessionCookieAssert.ExpiresIn(testBase, days);

    [Given("另有一名 Active 的 LDAP 員工在目錄中密碼為 {string}")]
    public async Task Given另有一名Ldap員工(string password)
    {
        var ldapServer = await LdapServer.Shared;
        var pwdFile = Path.GetTempFileName();
        await File.WriteAllTextAsync(pwdFile, ldapServer.ServicePassword);

        var opts = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue;
        opts.Url = $"ldaps://127.0.0.1:{ldapServer.Port}";
        opts.BaseDn = LdapServer.Base;
        opts.ServiceDn = LdapServer.ServiceDn;
        opts.ServicePasswordFile = pwdFile;
        opts.TrustedCertificatesDirectory = ldapServer.CaDirectory;
        opts.TimeoutSeconds = 2;

        var email = $"switch-ldap-{Guid.NewGuid():N}@1111.com.tw";
        var memberId = Guid.NewGuid();
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var ldif = $"dn: {dn}\nobjectClass: inetOrgPerson\nuid: {memberId:D}\ncn: {email}\nsn: Employee\nmail: {email}\nuserPassword: {password}\n";
        await Cli.RunAsync("docker", ["exec", "-i", ldapServer.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"], ldif);
        var uuid = Guid.Parse((await ldapServer.AdminReadAsync(dn, "entryUUID")).Single());

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = new Member
        {
            Id = memberId,
            Email = email,
            DisplayName = "LDAP Switch",
            AuthSource = AuthSources.Ldap,
            LdapEntryUuid = uuid,
            Status = MemberStatus.Active,
            Role = MemberRoles.Employee,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = DateTimeOffset.UtcNow,
            PasswordChangedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        this._members["ldap"] = member;
        scenarioContext["switchLdapPassword"] = password;
    }

    [When("該 LDAP 員工在瀏覽器 X 以 LDAP 密碼登入")]
    public Task WhenLdap員工在瀏覽器X登入() =>
        this.LoginAsync("ldap", "X", scenarioContext.Get<string>("switchLdapPassword"));

    private async Task<Member> MemberAsync(string name)
    {
        if (!this._members.TryGetValue(name, out var member))
        {
            member = await MemberSeeder.SeedMemberAsync(testBase.Factory, $"browser-{Guid.NewGuid():N}@example.com", MemberStatus.Active, Password);
            this._members[name] = member;
        }

        return member;
    }

    private async Task LoginSuccessfullyAsync(string name, string browser)
    {
        await this.LoginAsync(name, browser, Password);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        // 供「會員甲在瀏覽器 X 的 Session …」步驟使用（該步驟只查資料庫）。
        if (name == "甲")
        {
            BrowserSessions.Remember(scenarioContext, browser, testBase.Factory, this._browsers[browser]);
        }
    }

    private async Task LoginAsync(string name, string browser, string password)
    {
        var member = await this.MemberAsync(name);
        await this.PostAsync(browser, "/api/v1/auth/login", new LoginRequest(member.Email, password, null));
    }

    private async Task PostAsync(string browser, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (this._browsers.TryGetValue(browser, out var cookie))
        {
            request.Headers.Add("Cookie", cookie);
        }

        testBase.LastResponse = await testBase.Client.SendAsync(request);
        var text = await testBase.LastResponse.Content.ReadAsStringAsync();
        this._body = text.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(text) : default;
        if (testBase.LastResponse.Headers.TryGetValues("Set-Cookie", out var values)
            && values.FirstOrDefault(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal)) is { } setCookie)
        {
            this._browsers[browser] = setCookie.Split(';')[0];
        }
    }

    private Task RefreshAsync(string clientId, string refreshToken) =>
        token.PostTokenAsync(new Dictionary<string, string?>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = clientId,
        });
}
