using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Client;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public partial class SocialLoginSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private const string ProfileReturnUrl = "https://member.1111.com.tw/profile";
    private const string SessionCookieName = ".AspNetCore.Cookies";

    private HttpClient? _client;
    private Uri? _authorizeUrl;
    private string _currentEmail = string.Empty;
    private readonly Browser _main = new();
    private string? _challengeToken;
    private Member? _memberSnapshot;
    private Uri? _lastCallback;
    private Browser? _lastBrowser;

    // 不自動跟隨 302：要逐步檢查 Location；Cookie 由 Browser 手動帶。
    private HttpClient Client => this._client ??= testBase.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private FakeOidcProvider Idp => testBase.Factory.FakeIdp;

    private FakeFacebookProvider FacebookIdp => testBase.Factory.FakeFacebook;

    private Uri AuthorizeProvider(string provider, Uri authorizeUrl, bool consent = true) =>
        string.Equals(provider, "facebook", StringComparison.Ordinal)
            ? this.FacebookIdp.Authorize(authorizeUrl, consent)
            : this.Idp.Authorize(authorizeUrl, consent);

    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"$")]
    public async Task Given初始化測試伺服器並啟用提供者(string provider)
    {
        await testBase.StartAsync(factory => factory.SocialProviders.Add(provider));
    }

    [Given("^初始化測試伺服器，並啟用社群登入提供者 \"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public Task Given初始化測試伺服器並啟用兩個提供者(string first, string second) =>
        testBase.StartAsync(factory =>
        {
            factory.SocialProviders.AddRange([first, second]);
            factory.DbInterceptors.Add(this._linkGate);
        });

    [Given("^初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 \"([^\"]*)\"$")]
    public Task Given以預設端點啟用提供者(string provider) =>
        testBase.StartAsync(factory => factory.DefaultEndpointProviders.Add(provider));

    [Then("^提供者清單應依序為 \"([^\"]*)\"、\"([^\"]*)\"$")]
    public async Task Then提供者清單依序(string first, string second)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([first, second], body.GetProperty("providers").EnumerateArray().Select(item => item.GetString()!).ToArray());
    }

    [When("^前端查詢社群登入提供者清單$")]
    public async Task When查詢提供者清單() =>
        await testBase.SendAndRecordAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/external/providers"), this.Client);

    [Then("^提供者清單應只包含 \"([^\"]*)\"$")]
    public async Task Then提供者清單(string expected)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([expected], body.GetProperty("providers").EnumerateArray().Select(item => item.GetString()!).ToArray());
    }

    [Then("^提供者清單應為空$")]
    public async Task Then提供者清單為空()
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("providers").EnumerateArray());
    }

    // ---- 發起登入 ----

    [When("^瀏覽器開始以 \"([^\"]*)\" 社群登入$")]
    public Task When開始登入(string provider) => this.StartAsync(this.NewBrowser(), provider, null);

    [When("^瀏覽器開始以 \"([^\"]*)\" 社群登入，returnUrl 為 \"([^\"]*)\"$")]
    public Task When開始登入含ReturnUrl(string provider, string returnUrl) => this.StartAsync(this.NewBrowser(), provider, returnUrl);

    [Then("^回應不應導向任何網址$")]
    public void Then不應導向() => Assert.Null(testBase.LastResponse!.Headers.Location);

    [Then("^導向的網址應為假提供者的授權端點$")]
    public void Then導向假提供者()
    {
        var location = testBase.LastResponse!.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal(this.Idp.AuthorizationEndpoint.GetLeftPart(UriPartial.Path), location!.GetLeftPart(UriPartial.Path));
    }

    [Then("^授權網址的 client_id 應為本站在提供者註冊的 Client ID，response_type 為 \"([^\"]*)\"，scope 包含 \"([^\"]*)\"、\"([^\"]*)\"、\"([^\"]*)\"$")]
    public void Then授權參數(string responseType, string scope1, string scope2, string scope3)
    {
        var query = this.AuthorizeQuery();
        Assert.Equal(FakeOidcProvider.ClientId, query["client_id"]);
        Assert.Equal(responseType, query["response_type"]);
        var scopes = query["scope"].ToString().Split(' ');
        Assert.Contains(scope1, scopes);
        Assert.Contains(scope2, scopes);
        Assert.Contains(scope3, scopes);
    }

    [Then("^授權網址應帶有 state、nonce，以及 code_challenge_method 為 \"([^\"]*)\" 的 code_challenge$")]
    public void Then授權網址防護(string method)
    {
        var query = this.AuthorizeQuery();
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.False(string.IsNullOrEmpty(query["nonce"]));
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.Equal(method, query["code_challenge_method"]);
    }

    [Then("^授權網址的 redirect_uri 應為本站 \"([^\"]*)\" 的回呼端點$")]
    public void Then授權網址回呼(string provider) =>
        Assert.Equal($"/api/v1/auth/external/{provider}/callback", new Uri(this.AuthorizeQuery()["redirect_uri"].ToString()).AbsolutePath);

    [Then("^回應應設定 HttpOnly 的 OpenIddict 關聯 Cookie，用來綁定發起登入的瀏覽器$")]
    public void Then綁定Cookie()
    {
        var cookies = testBase.LastResponse!.Headers.GetValues("Set-Cookie");
        Assert.Contains(cookies, cookie => cookie.Contains("OpenIddict", StringComparison.Ordinal) && cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase));
    }

    // ---- 假提供者與完整流程 ----

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 已驗證、name \"([^\"]*)\"$")]
    [When("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 已驗證、name \"([^\"]*)\"$")]
    public void Given假提供者使用者(string subject, string email, string name) => this.SetUser(subject, email, name);

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 未驗證、name \"([^\"]*)\"$")]
    public void Given假提供者使用者未驗證(string subject, string email, string name)
    {
        this.Idp.User = new FakeUser(subject, email, false, name);
        this._currentEmail = email;
    }

    [Given("^已存在一名 Email (已驗證|未驗證) 的 (Active|Suspended|Pending) 會員，Email 為 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public async Task Given已存在本站會員(string verified, string status, string email, string password)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, Enum.Parse<MemberStatus>(status), password);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tracked = await db.Members.SingleAsync(candidate => candidate.Id == member.Id);
        tracked.EmailVerifiedAt = verified == "已驗證" ? testBase.TimeProvider.GetUtcNow() : null;
        await db.SaveChangesAsync();
        this._memberSnapshot = await this.FindMemberAsync(email);
        this._currentEmail = email;
    }

    [Then("^該會員的資料與既有登入方式應完全沒有被改動$")]
    public async Task Then會員資料沒有被改動()
    {
        var before = this._memberSnapshot!;
        var after = await this.FindMemberAsync(before.Email);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.Equal(before.DisplayName, after.DisplayName);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.EmailVerifiedAt?.ToUnixTimeMilliseconds(), after.EmailVerifiedAt?.ToUnixTimeMilliseconds());
        Assert.Equal(before.SecurityStamp, after.SecurityStamp);
        Assert.Equal(before.Role, after.Role);
        Assert.Equal(before.PhoneNumber, after.PhoneNumber);
        Assert.Equal(before.UpdatedAt?.ToUnixTimeMilliseconds(), after.UpdatedAt?.ToUnixTimeMilliseconds());
    }

    [Then("^該會員不應有任何 Session、登入紀錄與社群身分$")]
    public async Task Then沒有任何痕跡()
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(0, await db.Sessions.CountAsync(session => session.MemberId == member.Id));
        Assert.Equal(0, await db.LoginAttempts.CountAsync(attempt => attempt.MemberId == member.Id));
        Assert.Equal(0, await db.ExternalIdentities.CountAsync(identity => identity.MemberId == member.Id));
    }

    [Then("^Email 為 \"([^\"]*)\" 的會員應只綁定 (\\d+) 個社群身分$")]
    public async Task Then指定會員綁定數(string email, int count)
    {
        var member = await this.FindMemberAsync(email);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.ExternalIdentities.CountAsync(identity => identity.MemberId == member.Id));
    }

    [Then("^該會員應有 (\\d+) 個社群身分$")]
    public async Task Then社群身分數(int count)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.ExternalIdentities.CountAsync(identity => identity.MemberId == member.Id));
    }

    [Then("^Microsoft 應以內建整合註冊，租戶為 common，回呼端點為本站的 microsoft 回呼，並要求 openid、email、profile$")]
    public void ThenMicrosoft註冊()
    {
        var registration = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue.Registrations
            .Single(candidate => candidate.ProviderName == "Microsoft");
        Assert.Contains("common", registration.Issuer!.ToString());
        Assert.Equal("/api/v1/auth/external/microsoft/callback", registration.RedirectUri!.OriginalString);
        Assert.Superset(new HashSet<string> { "openid", "email", "profile" }, registration.Scopes);
    }

    [Given("^初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 \"([^\"]*)\"，且設定 \"([^\"]*)\" 為 \"([^\"]*)\"$")]
    public Task Given以預設端點啟用提供者且設定(string provider, string key, string value) =>
        testBase.StartAsync(factory =>
        {
            factory.DefaultEndpointProviders.Add(provider);
            factory.Settings[key] = value;
        });

    [Then("^Microsoft 應以內建整合註冊，租戶為 \"([^\"]*)\"，回呼端點為本站的 microsoft 回呼，並要求 openid、email、profile$")]
    public void ThenMicrosoft自訂租戶註冊(string tenant)
    {
        var registration = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue.Registrations
            .Single(candidate => candidate.ProviderName == "Microsoft");
        Assert.Contains(tenant, registration.Issuer!.ToString());
        Assert.Equal("/api/v1/auth/external/microsoft/callback", registration.RedirectUri!.OriginalString);
        Assert.Superset(new HashSet<string> { "openid", "email", "profile" }, registration.Scopes);
    }

    [Then("^資料庫應有 Email 為 \"([^\"]*)\" 的會員，狀態為 \"([^\"]*)\"，Email 未驗證，顯示名稱為 \"([^\"]*)\"，且沒有設定密碼$")]
    public async Task Then會員已建立Email未驗證(string email, string status, string displayName)
    {
        var member = await this.FindMemberAsync(email);
        Assert.Equal(Enum.Parse<MemberStatus>(status), member.Status);
        Assert.Null(member.EmailVerifiedAt);
        Assert.Equal(displayName, member.DisplayName);
        Assert.Null(member.PasswordHash);
        this._currentEmail = email;
    }

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 已驗證、沒有 name$")]
    public void Given假提供者使用者沒有名稱(string subject, string email) => this.SetUser(subject, email, null);

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email 已驗證、name 為 (\\d+) 個字的字串$")]
    public void Given假提供者使用者長名稱(string subject, string email, int length) => this.SetUser(subject, email, new string('字', length));

    [Given("^瀏覽器已以 \"([^\"]*)\" 社群登入並在提供者端同意$")]
    [When("^瀏覽器以 \"([^\"]*)\" 社群登入並在提供者端同意$")]
    public Task When社群登入並同意(string provider) => this.LoginAsync(this.NewBrowser(), provider, null);

    [Given("^瀏覽器以 \"([^\"]*)\" 社群登入，returnUrl 為 \"([^\"]*)\"，並在提供者端同意$")]
    [When("^瀏覽器以 \"([^\"]*)\" 社群登入，returnUrl 為 \"([^\"]*)\"，並在提供者端同意$")]
    public Task When社群登入含ReturnUrl並同意(string provider, string returnUrl) => this.LoginAsync(this.NewBrowser(), provider, returnUrl);

    [When("^瀏覽器以 \"([^\"]*)\" 社群登入，但(.+)$")]
    public async Task When社群登入但被竄改(string provider, string tampering)
    {
        switch (tampering)
        {
            case "使用者在提供者端取消授權":
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl, consent: false);
                break;
            case "回呼的 state 被改成其他值":
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl, callback: url => Replace(url, "state", "tampered-state"));
                break;
            case "回呼沒有帶 state":
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl, callback: url => Replace(url, "state", null));
                break;
            case "提供者簽發的 id_token，其 nonce 與發起時不同":
                this.Idp.Fault = IdTokenFault.WrongNonce;
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl);
                break;
            case "提供者簽發的 id_token，其簽章金鑰不在公布的 JWKS 中":
                this.Idp.Fault = IdTokenFault.UnpublishedSigningKey;
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl);
                break;
            case "提供者簽發的 id_token，其 audience 不是本站 Client ID":
                this.Idp.Fault = IdTokenFault.WrongAudience;
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl);
                break;
            case "回呼的瀏覽器沒有帶發起時的綁定 Cookie":
                await this.LoginAsync(this.NewBrowser(), provider, ProfileReturnUrl, callbackBrowser: this.FreshBrowser());
                break;
            default:
                throw new InvalidOperationException($"未定義的竄改狀況：{tampering}");
        }
    }

    [When("^(\\d+) 個瀏覽器同時以 \"([^\"]*)\" 社群登入並在提供者端同意$")]
    public async Task When多個瀏覽器同時登入(int count, string provider)
    {
        // 各瀏覽器先走完「發起登入 → 提供者同意」，再同時打回呼端點，讓它們在資料庫裡搶著建立同一個會員。
        var browsers = Enumerable.Range(0, count).Select(_ => this.FreshBrowser()).ToArray();
        var callbacks = new List<Uri>();
        foreach (var browser in browsers)
        {
            var start = await browser.GetAsync(this.Client, new Uri($"/api/v1/auth/external/{provider}/login?returnUrl={Uri.EscapeDataString(ProfileReturnUrl)}", UriKind.Relative));
            callbacks.Add(this.AuthorizeProvider(provider, start.Headers.Location!));
        }

        var responses = await Task.WhenAll(browsers.Select((browser, index) => browser.GetAsync(this.Client, callbacks[index])));
        scenarioContext.Set(responses, "raceResponses");
        this._currentEmail = (string.Equals(provider, "facebook", StringComparison.Ordinal) ? this.FacebookIdp.User.Email : this.Idp.User.Email)!;
    }

    [Then("^每個瀏覽器的回呼都應為 302 並導向 returnUrl，且都發行 Session Cookie$")]
    public void Then每個回呼都成功()
    {
        foreach (var response in scenarioContext.Get<HttpResponseMessage[]>("raceResponses"))
        {
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal(ProfileReturnUrl, response.Headers.Location?.ToString());
            Assert.NotNull(SessionCookieOf(response));
        }
    }

    [Then("^資料庫中 Email 為 \"([^\"]*)\" 的會員應只有 (\\d+) 位$")]
    public async Task Then會員數量(string email, int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.Members.CountAsync(member => member.Email == email));
    }

    // ---- 結果斷言 ----

    [Then("^導向的網址應為 \"([^\"]*)\"$")]
    public void Then導向網址(string expected) => Assert.Equal(expected, testBase.LastResponse!.Headers.Location?.ToString());

    [Then("^回應應發行 Session Cookie$")]
    public void Then發行SessionCookie() => Assert.NotNull(SessionCookieOf(testBase.LastResponse!));

    [Then("^回應不應發行 Session Cookie$")]
    public void Then不發行SessionCookie() => Assert.Null(SessionCookieOf(testBase.LastResponse!));

    [Then("^資料庫應有 Email 為 \"([^\"]*)\" 的會員，狀態為 \"([^\"]*)\"，Email 已驗證，顯示名稱為 \"([^\"]*)\"，且沒有設定密碼$")]
    public async Task Then會員已建立(string email, string status, string displayName)
    {
        var member = await this.FindMemberAsync(email);
        Assert.Equal(Enum.Parse<MemberStatus>(status), member.Status);
        Assert.NotNull(member.EmailVerifiedAt);
        Assert.Equal(displayName, member.DisplayName);
        Assert.Null(member.PasswordHash);
        this._currentEmail = email;
    }

    [Then("^資料庫應有 Email 為 \"([^\"]*)\" 的會員，顯示名稱長度為 (\\d+)$")]
    public async Task Then顯示名稱長度(string email, int length)
    {
        var member = await this.FindMemberAsync(email);
        Assert.Equal(length, member.DisplayName.Length);
    }

    [Then("^資料庫不應有 Email 為 \"([^\"]*)\" 的會員$")]
    public async Task Then沒有會員(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.Members.AnyAsync(member => member.Email == email));
    }

    [Then("^資料庫不應有提供者使用者代號為 \"([^\"]*)\" 的社群身分$")]
    public async Task Then沒有社群身分(string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.ExternalIdentities.AnyAsync(identity => identity.Subject == subject));
    }

    [Then("^該會員應綁定 \"([^\"]*)\" 社群身分，提供者使用者代號為 \"([^\"]*)\"$")]
    public async Task Then已綁定社群身分(string provider, string subject)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var identity = await db.ExternalIdentities.SingleAsync(candidate => candidate.Provider == provider && candidate.Subject == subject);
        Assert.Equal(member.Id, identity.MemberId);
    }

    [Then("^以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 \"([^\"]*)\"$")]
    public async Task Then以Cookie查詢會員資料(string email)
    {
        var cookie = SessionCookieOf(testBase.LastResponse!);
        Assert.NotNull(cookie);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", cookie);
        var response = await this.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(email, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
    }

    [Then("^該會員應有 (\\d+) 筆成功的登入紀錄，登入方式為 \"([^\"]*)\"，且關聯本次建立的 Session$")]
    public async Task Then登入紀錄(int count, string method)
    {
        var member = await this.FindMemberAsync(this.Idp.User.Email!);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var attempts = await db.LoginAttempts.Where(attempt => attempt.MemberId == member.Id).ToListAsync();
        Assert.Equal(count, attempts.Count);
        Assert.All(attempts, attempt =>
        {
            Assert.True(attempt.Succeeded);
            Assert.Equal(method, attempt.Method);
        });
        var sessionIds = await db.Sessions.Where(session => session.MemberId == member.Id).Select(session => session.Id).ToListAsync();
        Assert.Equal(sessionIds.Order(), attempts.Select(attempt => attempt.SessionId!.Value).Order());
    }

    [Then("^該會員應有 (\\d+) 筆登入方式為 \"([^\"]*)\" 的成功登入紀錄$")]
    public async Task Then成功紀錄筆數(int count, string method)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.LoginAttempts.CountAsync(attempt => attempt.MemberId == member.Id && attempt.Succeeded && attempt.Method == method));
    }

    [Then("^該會員應只綁定 (\\d+) 個社群身分$")]
    public async Task Then綁定數(int count)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.ExternalIdentities.CountAsync(identity => identity.MemberId == member.Id));
    }

    [Given("^該會員已累積 (\\d+) 次失敗登入$")]
    public Task Given累積失敗(int count) => LoginThrottleData.SetAsync(testBase.Factory, this._currentEmail, count);

    [Then("^該會員的失敗登入次數應為 (\\d+)$")]
    public async Task Then失敗次數(int count) =>
        Assert.Equal(count, await LoginThrottleData.FailedCountAsync(testBase.Factory, this._currentEmail));

    [Given("^該會員的密碼登入已停用$")]
    public Task Given密碼登入停用() => LoginThrottleData.SetAsync(testBase.Factory, this._currentEmail, LoginBackoffPolicy.DisableThreshold, disabled: true);

    [Given("^該會員正在登入退避中$")]
    public async Task Given退避中()
    {
        var key = await LoginThrottleData.KeyAsync(testBase.Factory, this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        db.LoginBackoffs.Add(new LoginBackoff
        {
            AccountKey = key,
            Ip = LoginBackoffPolicy.IpKey(System.Net.IPAddress.Parse(this._main.Ip ?? IdentityApiWebApplicationFactory.TrustedProxyIp)),
            FailedCount = 6,
            LastFailureAt = now,
            RetryAt = now.AddMinutes(5),
        });
        await db.SaveChangesAsync();
    }

    [StepDefinition("^以該會員的 Email 與密碼自瀏覽器所用的 IP 登入應回應 (\\d+)$")]
    public async Task Then同IP登入(int status)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = this._currentEmail, password = "Any@Passw0rd1" }),
        };
        if (this._main.Ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", this._main.Ip);
        }

        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
    }

    // 以實際登入得到 403 驗證，不只查資料庫欄位。
    [Then("^該會員的密碼登入應仍為停用$")]
    public Task Then仍停用() => this.Then同IP登入(403);

    [When("^該會員以目前密碼 \"([^\"]*)\" 與新密碼 \"([^\"]*)\" 呼叫修改密碼 API$")]
    public async Task When修改密碼(string current, string next)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/password")
        {
            Content = JsonContent.Create(new { currentPassword = current, newPassword = next, confirmPassword = next }),
        };
        request.Headers.Add("Cookie", scenarioContext.Get<string>("socialSessionCookie"));
        await testBase.SendAndRecordAsync(request, this.Client);
    }

    [Then("^該會員仍沒有設定密碼$")]
    public async Task Then仍沒有密碼() => Assert.Null((await this.FindMemberAsync(this._currentEmail)).PasswordHash);

    [Given("^瀏覽器從 IP \"([^\"]*)\" 使用 \"([^\"]*)\" 連線$")]
    public void Given瀏覽器連線來源(string ip, string browserAlias)
    {
        this._main.Ip = ip;
        this._main.UserAgent = TestUserAgents.ByAlias[browserAlias];
    }

    [Given("^該會員已被停權$")]
    public Task Given該會員被停權() => this.UpdateMemberAsync(member => member.Status = MemberStatus.Suspended);

    [When("^瀏覽器重放剛才的社群登入回呼$")]
    public async Task When重放回呼()
    {
        var response = await this._lastBrowser!.GetAsync(this.Client, this._lastCallback!);
        await testBase.RecordAsync(response);
    }

    [Then("^該社群身分的最後登入時間應為目前時間$")]
    public async Task Then最後登入時間()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await this.FindMemberAsync(this._currentEmail);
        var identity = await db.ExternalIdentities.SingleAsync(candidate => candidate.MemberId == member.Id);
        Assert.Equal(testBase.TimeProvider.GetUtcNow(), identity.LastLoginAt!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Then("^該會員應有 (\\d+) 個 Session$")]
    public async Task Then會員Session數(int count)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await db.Sessions.CountAsync(session => session.MemberId == member.Id));
    }

    [Then("^該會員應有 1 筆失敗的登入紀錄，原因為 \"([^\"]*)\"，登入方式為 \"([^\"]*)\"$")]
    public async Task Then最新失敗紀錄(string reason, string method)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var failed = await db.LoginAttempts.Where(attempt => attempt.MemberId == member.Id && !attempt.Succeeded).SingleAsync();
        Assert.Equal(reason, failed.FailureReason);
        Assert.Equal(method, failed.Method);
    }

    // ---- 內部 ----

    // 一般步驟共用同一個瀏覽器（Cookie 會保留，例如信任裝置 Cookie）；要換瀏覽器的情境才另外開新的。
    private Browser NewBrowser() => this._main;

    private Browser FreshBrowser() => new(this._main.Ip, this._main.UserAgent);

    private async Task UpdateMemberAsync(Action<Member> change)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._currentEmail);
        change(member);
        await db.SaveChangesAsync();
    }

    private void SetUser(string subject, string email, string? name)
    {
        // 「超長 Email」以 300 個字元的合法格式地址代表（本機部分 288 個 a）。
        if (email.StartsWith("超長 Email", StringComparison.Ordinal))
        {
            email = new string('a', 288) + "@example.com";
        }

        this.Idp.User = new FakeUser(subject, email, true, name);
        this._currentEmail = email;
    }

    private async Task StartAsync(Browser browser, string provider, string? returnUrl)
    {
        var path = $"/api/v1/auth/external/{provider}/login" + (returnUrl is null ? string.Empty : $"?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var response = await browser.GetAsync(this.Client, new Uri(path, UriKind.Relative));
        await testBase.RecordAsync(response);
        this._authorizeUrl = response.Headers.Location;
    }

    // 完整流程：發起登入 → 瀏覽器到提供者授權頁（同意或取消）→ 提供者導回本站回呼端點。
    private async Task LoginAsync(Browser browser, string provider, string? returnUrl, bool consent = true, Func<Uri, Uri>? callback = null, Browser? callbackBrowser = null)
    {
        await this.StartAsync(browser, provider, returnUrl);
        Assert.Equal(HttpStatusCode.Found, testBase.LastResponse!.StatusCode);
        var callbackUrl = this.AuthorizeProvider(provider, this._authorizeUrl!, consent);
        this._lastBrowser = callbackBrowser ?? browser;
        this._lastCallback = callback?.Invoke(callbackUrl) ?? callbackUrl;
        var response = await this._lastBrowser.GetAsync(this.Client, this._lastCallback);
        await testBase.RecordAsync(response);
        if (SessionCookieOf(response) is { } cookie)
        {
            scenarioContext.Set(cookie, "socialSessionCookie");
        }

        // 回呼導到補填頁並帶補填票證時記下來（重放回呼會拿到第二張，第一張另外留著）。
        if (response.Headers.Location is { Query.Length: > 0 } signupLocation
            && QueryHelpers.ParseQuery(signupLocation.Query).TryGetValue("ticket", out var signupTicket))
        {
            this._firstTicket = this._ticket;
            this._ticket = signupTicket;
        }

        // 回呼導到登入頁並帶第二步票證時記下來，後續「完成第二步」的步驟才有票證可用。
        if (response.Headers.Location is { Query.Length: > 0 } location
            && QueryHelpers.ParseQuery(location.Query).TryGetValue("challengeToken", out var token))
        {
            this._challengeToken = token;
        }

        this._currentEmail = (string.Equals(provider, "facebook", StringComparison.Ordinal) ? this.FacebookIdp.User.Email : this.Idp.User.Email) ?? this._currentEmail;
    }

    private static Uri Replace(Uri url, string key, string? value)
    {
        var query = QueryHelpers.ParseQuery(url.Query).ToDictionary(pair => pair.Key, pair => (string?)pair.Value.ToString());
        if (value is null)
        {
            query.Remove(key);
        }
        else
        {
            query[key] = value;
        }

        return new Uri(QueryHelpers.AddQueryString(url.GetLeftPart(UriPartial.Path), query));
    }

    private Dictionary<string, Microsoft.Extensions.Primitives.StringValues> AuthorizeQuery() =>
        QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query);

    private async Task<Member> FindMemberAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.SingleAsync(member => member.Email == email);
    }

    // 只認「有值」的 Session Cookie：登出或清除時的過期 Set-Cookie 不算發行。
    private static string? SessionCookieOf(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return null;
        }

        var cookie = values.Select(value => value.Split(';')[0].Trim()).FirstOrDefault(pair => pair.StartsWith(SessionCookieName + "=", StringComparison.Ordinal));
        return cookie is null || cookie.Length == SessionCookieName.Length + 1 ? null : cookie;
    }

    // 模擬一個瀏覽器：自己的 Cookie 罐（Domain=.1111.com.tw 的 Cookie 在測試主機下無法由 HttpClient 自動保存）。
    private sealed class Browser(string? ip = null, string? userAgent = null)
    {
        private readonly Dictionary<string, string> _cookies = [];

        public void SetCookie(string pair)
        {
            var parts = pair.Split('=', 2);
            this._cookies[parts[0]] = parts.Length > 1 ? parts[1] : string.Empty;
        }

        public void RemoveCookie(string name) => this._cookies.Remove(name);

        public IReadOnlyDictionary<string, string> GetCookies() => this._cookies;

        public string? Ip { get; set; } = ip;

        public string? UserAgent { get; set; } = userAgent;

        public Task<HttpResponseMessage> GetAsync(HttpClient client, Uri url) => this.SendAsync(client, new HttpRequestMessage(HttpMethod.Get, url));

        public async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request)
        {
            if (this.Ip is not null)
            {
                request.Headers.Add("X-Forwarded-For", this.Ip);
            }

            if (!string.IsNullOrEmpty(this.UserAgent))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", this.UserAgent);
            }

            if (this._cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", this._cookies.Select(pair => $"{pair.Key}={pair.Value}")));
            }

            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var pair in setCookies.Select(value => value.Split(';')[0].Trim().Split('=', 2)))
                {
                    this._cookies[pair[0]] = pair.Length > 1 ? pair[1] : string.Empty;
                }
            }

            return response;
        }
    }
}
