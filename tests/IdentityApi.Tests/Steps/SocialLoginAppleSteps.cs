using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Client;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class SocialLoginSteps
{
    private readonly List<string> _tempFiles = [];
    private string? _lastCompleteTicket;
    private HttpResponseMessage? _lastFormPostResponse;

    [AfterScenario]
    public void CleanupAppleTempFiles()
    {
        foreach (var path in this._tempFiles)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // 測試暫存檔清理失敗不影響測試結果
            }
        }
    }

    [Given("^初始化測試伺服器，並以 PrivateKeyFile 啟用社群登入提供者 \"apple\"$")]
    public async Task Given以PrivateKeyFile啟用Apple()
    {
        await testBase.StartAsync(factory =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"apple-test-{Guid.NewGuid():N}.p8");
            File.WriteAllText(path, factory.ApplePrivateKeyPem);
            this._tempFiles.Add(path);
            factory.SocialProviders.Add("apple");
            factory.Settings["Social:Apple:PrivateKeyFile"] = path;
            factory.Settings["Social:Apple:PrivateKey"] = string.Empty;
        });
    }

    [Given("^初始化測試伺服器，並以含字面換行的 PrivateKey 啟用社群登入提供者 \"apple\"$")]
    public async Task Given以字面換行PrivateKey啟用Apple()
    {
        await testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add("apple");
            factory.Settings["Social:Apple:PrivateKey"] = factory.ApplePrivateKeyPem.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        });
    }

    [Given("^初始化測試伺服器，並以無效的 Apple 設定啟用：(.+)$")]
    public async Task Given以無效Apple設定啟用(string invalidCase)
    {
        await testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add("apple");
            switch (invalidCase)
            {
                case "缺少 ClientId":
                    factory.Settings["Social:Apple:ClientId"] = string.Empty;
                    break;
                case "缺少 TeamId":
                    factory.Settings["Social:Apple:TeamId"] = string.Empty;
                    break;
                case "缺少 KeyId":
                    factory.Settings["Social:Apple:KeyId"] = string.Empty;
                    break;
                case "缺少私鑰":
                    factory.Settings["Social:Apple:PrivateKey"] = string.Empty;
                    break;
                case "無效的私鑰格式":
                    factory.Settings["Social:Apple:PrivateKey"] = "not-a-valid-pkcs8-pem";
                    break;
                case "RSA 私鑰而非 ECDSA P-256":
                    using (var rsa = RSA.Create(2048))
                    {
                        factory.Settings["Social:Apple:PrivateKey"] = rsa.ExportPkcs8PrivateKeyPem();
                    }
                    break;
                case "PrivateKeyFile 指向不存在的檔案，即使同時設有有效 PrivateKey":
                    factory.Settings["Social:Apple:PrivateKeyFile"] = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.p8");
                    break;
                case "PrivateKeyFile 內容無效，即使同時設有有效 PrivateKey":
                    var invalidPath = Path.Combine(Path.GetTempPath(), $"apple-invalid-{Guid.NewGuid():N}.p8");
                    File.WriteAllText(invalidPath, "corrupted-p8-content");
                    this._tempFiles.Add(invalidPath);
                    factory.Settings["Social:Apple:PrivateKeyFile"] = invalidPath;
                    break;
                default:
                    throw new InvalidOperationException($"未定義的無效 Apple 設定情境：{invalidCase}");
            }
        });
    }

    [Then("^啟動日誌不應包含 Apple 私鑰內容$")]
    public void Then日誌不含私鑰()
    {
        var pemLines = testBase.Factory.ApplePrivateKeyPem
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith("-----", StringComparison.Ordinal))
            .ToArray();

        Assert.All(testBase.Factory.Logs, entry =>
        {
            Assert.False(entry.ContainsText("BEGIN PRIVATE KEY"));
            foreach (var line in pemLines)
            {
                Assert.False(entry.ContainsText(line));
            }
        });
    }

    [Then("^日誌不應包含剛才的 Apple 完成票證原文$")]
    public void Then日誌不含完成票證()
    {
        Assert.False(string.IsNullOrEmpty(this._lastCompleteTicket));
        Assert.All(testBase.Factory.Logs, entry => Assert.False(entry.ContainsText(this._lastCompleteTicket!)));
    }

    [Then("^Apple 應以通用 OIDC 註冊，Issuer 為 \"([^\"]*)\"，回呼端點為 \"([^\"]*)\"，並包含 scope \"([^\"]*)\"$")]
    public void ThenApple通用OIDC註冊(string issuer, string redirectPath, string scopeCsv)
    {
        var registration = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue.Registrations
            .Single(candidate => string.Equals(candidate.ProviderName, "apple", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(issuer, registration.Issuer!.ToString().TrimEnd('/'));
        Assert.Equal(redirectPath, registration.RedirectUri!.OriginalString);
        var expectedScopes = scopeCsv.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Superset(new HashSet<string>(expectedScopes), registration.Scopes);
    }

    [Then("^授權網址的 client_id 應為 Apple Client ID，response_type 為 \"([^\"]*)\"，response_mode 為 \"([^\"]*)\"，scope 包含 \"([^\"]*)\"、\"([^\"]*)\"、\"([^\"]*)\"$")]
    public void ThenApple授權參數(string responseType, string responseMode, string scope1, string scope2, string scope3)
    {
        var query = this.AuthorizeQuery();
        Assert.Equal(FakeOidcProvider.AppleClientId, query["client_id"]);
        Assert.Equal(responseType, query["response_type"]);
        Assert.Equal(responseMode, query["response_mode"]);
        var scopes = query["scope"].ToString().Split(' ');
        Assert.Contains(scope1, scopes);
        Assert.Contains(scope2, scopes);
        Assert.Contains(scope3, scopes);
    }

    [Given("^假提供者的 Apple 使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、email_verified 為 (.+)、is_private_email 為 (.+)$")]
    public void Given假提供者Apple使用者(string subject, string email, string emailVerifiedSpec, string isPrivateSpec)
    {
        if (email.StartsWith("超長 Email", StringComparison.Ordinal))
        {
            email = new string('a', 288) + "@example.com";
        }

        this.Idp.User = new FakeUser(subject, email, true, null);
        this.Idp.EmailVerifiedClaim = ParseClaimSpec(emailVerifiedSpec);
        this.Idp.IsPrivateEmailClaim = ParseClaimSpec(isPrivateSpec);
        this._currentEmail = email;
    }

    [Given("^假提供者的 Apple 使用者為 sub \"([^\"]*)\"、省略 email、email_verified 省略、is_private_email 省略$")]
    public void Given假提供者Apple使用者無Email(string subject)
    {
        this.Idp.User = new FakeUser(subject, null, false, null);
        this.Idp.EmailVerifiedClaim = ClaimControl.Omit;
        this.Idp.IsPrivateEmailClaim = null;
    }

    [When("^瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 \"([^\"]*)\"，首次授權 user 為 (.+)$")]
    public async Task WhenAppleFormPost停在303含User(string returnUrl, string userJson)
    {
        await this.SendAppleFormPostAsync(this.NewBrowser(), returnUrl == "(無)" ? null : returnUrl, consent: true, userJson: userJson == "(無)" ? null : userJson);
    }

    [Given("^瀏覽器完成 Apple form_post 登入，returnUrl 為 \"([^\"]*)\"，首次授權 user 為 (.+)$")]
    [When("^瀏覽器完成 Apple form_post 登入，returnUrl 為 \"([^\"]*)\"，首次授權 user 為 (.+)$")]
    public async Task When完成AppleFormPost登入含User(string returnUrl, string userJson)
    {
        await this.SendAppleFormPostAsync(this.NewBrowser(), returnUrl == "(無)" ? null : returnUrl, consent: true, userJson: userJson == "(無)" ? null : userJson);
        Assert.Equal(HttpStatusCode.SeeOther, testBase.LastResponse!.StatusCode);
        await this.FollowCompleteGetAsync(this.NewBrowser());
    }

    [Given("^瀏覽器完成 Apple form_post 登入，returnUrl 為 \"([^\"]*)\"$")]
    [When("^瀏覽器完成 Apple form_post 登入，returnUrl 為 \"([^\"]*)\"$")]
    public Task When完成AppleFormPost登入(string returnUrl) =>
        this.When完成AppleFormPost登入含User(returnUrl, "(無)");

    [When("^瀏覽器以 Apple form_post 登入，但(.+)$")]
    public async Task WhenAppleFormPost登入被竄改(string tampering)
    {
        switch (tampering)
        {
            case "使用者在提供者端取消授權":
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: false, userJson: null);
                break;
            case "回呼的 state 被改成其他值":
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null, mutateForm: f => f["state"] = "tampered-state");
                break;
            case "回呼沒有帶 state":
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null, mutateForm: f => f.Remove("state"));
                break;
            case "提供者簽發的 id_token，其 nonce 與發起時不同":
                this.Idp.Fault = IdTokenFault.WrongNonce;
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null);
                break;
            case "提供者簽發的 id_token，其簽章金鑰不在公布的 JWKS 中":
                this.Idp.Fault = IdTokenFault.UnpublishedSigningKey;
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null);
                break;
            case "提供者簽發的 id_token，其 audience 不是本站 Client ID":
                this.Idp.Fault = IdTokenFault.WrongAudience;
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null);
                break;
            case "回呼的瀏覽器沒有帶發起時的綁定 Cookie":
                await this.SendAppleFormPostAsync(this.NewBrowser(), ProfileReturnUrl, consent: true, userJson: null, callbackBrowser: this.FreshBrowser());
                break;
            default:
                throw new InvalidOperationException($"未定義的竄改狀況：{tampering}");
        }
    }

    [When("^瀏覽器跟隨 303 完成同站 GET 回呼$")]
    public Task When跟隨303完成同站GET回呼() => this.FollowCompleteGetAsync(this.NewBrowser());

    [When("^瀏覽器重放剛才的 Apple 完成票證$")]
    public async Task When重放Apple完成票證()
    {
        var url = new Uri($"/api/v1/auth/external/apple/callback/complete?ticket={Uri.EscapeDataString(this._lastCompleteTicket!)}", UriKind.Relative);
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, url));
    }

    [When("^瀏覽器以剛才的 Apple 完成票證呼叫 \"([^\"]*)\" 的完成端點$")]
    public async Task When跨提供者呼叫完成端點(string provider)
    {
        var url = new Uri($"/api/v1/auth/external/{provider}/callback/complete?ticket={Uri.EscapeDataString(this._lastCompleteTicket!)}", UriKind.Relative);
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, url));
    }

    [When("^瀏覽器以偽造的完成票證 \"([^\"]*)\" 呼叫 Apple 完成端點$")]
    public async Task When偽造票證呼叫完成端點(string fakeTicket)
    {
        var url = new Uri($"/api/v1/auth/external/apple/callback/complete?ticket={Uri.EscapeDataString(fakeTicket)}", UriKind.Relative);
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, url));
    }

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"apple\"，returnUrl 為 \"([^\"]*)\"，跨站 form_post 回呼（不帶 Session Cookie）並在提供者端同意$")]
    public async Task When跨站FormPost綁定Apple(string session, string returnUrl)
    {
        var browser = this.FreshBrowser();
        browser.SetCookie(this._sessions[session]);
        var startPath = $"/api/v1/member/social-identities/apple/link" + (returnUrl == "(無)" ? string.Empty : $"?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var startResponse = await browser.GetAsync(this.Client, new Uri(startPath, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Found, startResponse.StatusCode);

        var (redirectUri, formFields) = this.Idp.AuthorizeFormPost(startResponse.Headers.Location!, consent: true);

        // 模擬跨站 POST：瀏覽器不會送出 SameSite=Lax 的 Session Cookie，只帶 OpenIddict 關聯 Cookie。
        var crossSiteBrowser = this.FreshBrowser();
        if (startResponse.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var c in setCookies.Where(c => c.Contains("OpenIddict", StringComparison.Ordinal)))
            {
                crossSiteBrowser.SetCookie(c.Split(';', 2)[0].Trim());
            }
        }

        var postRequest = new HttpRequestMessage(HttpMethod.Post, redirectUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        var postResponse = await crossSiteBrowser.SendAsync(this.Client, postRequest);
        await testBase.RecordAsync(postResponse);
        Assert.Equal(HttpStatusCode.SeeOther, postResponse.StatusCode);

        // 303 導回同站 GET /callback/complete：此時瀏覽器會正常攜帶 SameSite=Lax 的 Session Cookie。
        var completeResponse = await browser.GetAsync(this.Client, postResponse.Headers.Location!);
        await testBase.RecordAsync(completeResponse);
    }

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"apple\"，returnUrl 為 \"([^\"]*)\"，並在提供者端取消 form_post$")]
    public async Task When綁定Apple取消FormPost(string session, string returnUrl)
    {
        var browser = this.FreshBrowser();
        browser.SetCookie(this._sessions[session]);
        var startPath = $"/api/v1/member/social-identities/apple/link?returnUrl={Uri.EscapeDataString(returnUrl)}";
        var startResponse = await browser.GetAsync(this.Client, new Uri(startPath, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Found, startResponse.StatusCode);

        var (redirectUri, formFields) = this.Idp.AuthorizeFormPost(startResponse.Headers.Location!, consent: false);
        var postRequest = new HttpRequestMessage(HttpMethod.Post, redirectUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        await testBase.RecordAsync(await browser.SendAsync(this.Client, postRequest));
    }

    [Then("^假提供者應已驗證過 ES256 client_secret JWT$")]
    public void Then驗證ES256ClientSecret()
    {
        Assert.False(string.IsNullOrEmpty(this.Idp.LastClientSecretJwt));
        Assert.True(this.Idp.TokenRequestCount >= 1);
    }

    [Then("^導向的網址應為同站 Apple 完成端點，且不含 email 或 sub 等個資$")]
    public void Then導向同站完成端點且無個資()
    {
        var location = testBase.LastResponse!.Headers.Location;
        Assert.NotNull(location);
        var pathAndQuery = location!.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
        Assert.StartsWith("/api/v1/auth/external/apple/callback/complete?ticket=", pathAndQuery, StringComparison.Ordinal);
        var query = QueryHelpers.ParseQuery(location.IsAbsoluteUri ? location.Query : new Uri("https://dummy" + pathAndQuery).Query);
        this._lastCompleteTicket = query["ticket"].ToString();
        Assert.False(string.IsNullOrEmpty(this._lastCompleteTicket));
        Assert.DoesNotContain(this.Idp.User.Subject, pathAndQuery, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(this.Idp.User.Email))
        {
            Assert.DoesNotContain(this.Idp.User.Email, pathAndQuery, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Uri.EscapeDataString(this.Idp.User.Email), pathAndQuery, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Then("^已綁定清單應只有 \"([^\"]*)\"，hasPassword 為 (true|false)$")]
    public async Task Then已綁定清單僅提供者(string provider, string hasPassword)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var items = body.GetProperty("items").EnumerateArray().ToList();
        var item = Assert.Single(items);
        Assert.Equal(provider, item.GetProperty("provider").GetString());
        Assert.True(item.TryGetProperty("linkedAt", out var linkedAt) && linkedAt.ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.Equal(bool.Parse(hasPassword), body.GetProperty("hasPassword").GetBoolean());
    }

    [Given("^已存在一名 Email 已驗證的員工帳號，Email 為 \"([^\"]*)\"$")]
    public async Task Given已存在員工帳號(string email)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, "P@ssw0rd2026!");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tracked = await db.Members.SingleAsync(candidate => candidate.Id == member.Id);
        tracked.AuthSource = AuthSources.Ldap;
        tracked.Role = MemberRoles.Employee;
        tracked.PasswordHash = null;
        tracked.LdapEntryUuid ??= Guid.NewGuid();
        tracked.EmailVerifiedAt = testBase.TimeProvider.GetUtcNow();
        await db.SaveChangesAsync();
        this._currentEmail = email;
    }

    [Given("^已存在一名已登入的員工帳號 \"([^\"]*)\" 並記下 Session 為 \"([^\"]*)\"$")]
    public async Task Given已登入員工帳號(string email, string session)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, "P@ssw0rd2026!");
        var response = await this.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "P@ssw0rd2026!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        this._sessions[session] = SessionCookieOf(response)!;

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tracked = await db.Members.SingleAsync(candidate => candidate.Id == member.Id);
        tracked.AuthSource = AuthSources.Ldap;
        tracked.Role = MemberRoles.Employee;
        tracked.PasswordHash = null;
        tracked.LdapEntryUuid ??= Guid.NewGuid();
        tracked.EmailVerifiedAt = testBase.TimeProvider.GetUtcNow();
        await db.SaveChangesAsync();
        this._currentEmail = email;
    }

    [When("^以 Session \"([^\"]*)\" 呼叫 GET /api/v1/member/social-identities/apple/link$")]
    public Task When以Session呼叫Apple綁定(string session) =>
        this.SessionSendAsync(session, HttpMethod.Get, "/api/v1/member/social-identities/apple/link", null);

    [Then("^回應應包含安全標頭 Cache-Control \"([^\"]*)\" 與 Referrer-Policy \"([^\"]*)\"$")]
    public void Then回應包含安全標頭(string cacheControl, string referrerPolicy)
    {
        var response = testBase.LastResponse!;
        Assert.True(response.Headers.TryGetValues("Cache-Control", out var ccValues) && ccValues.Any(v => v.Contains(cacheControl, StringComparison.OrdinalIgnoreCase)));
        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var rpValues) && rpValues.Any(v => string.Equals(v, referrerPolicy, StringComparison.OrdinalIgnoreCase)));
    }

    private async Task SendAppleFormPostAsync(
        Browser browser,
        string? returnUrl,
        bool consent,
        string? userJson,
        Action<Dictionary<string, string>>? mutateForm = null,
        Browser? callbackBrowser = null)
    {
        await this.StartAsync(browser, "apple", returnUrl);
        Assert.Equal(HttpStatusCode.Found, testBase.LastResponse!.StatusCode);

        var (redirectUri, formFields) = this.Idp.AuthorizeFormPost(this._authorizeUrl!, consent, userJson);
        mutateForm?.Invoke(formFields);

        // 模擬跨站 form_post：只攜帶 OpenIddict 關聯 Cookie，不攜帶 SameSite=Lax 的 Session 與 trusted_device Cookie。
        var postBrowser = callbackBrowser ?? this.CreateCrossSitePostBrowser(browser);
        var request = new HttpRequestMessage(HttpMethod.Post, redirectUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        var response = await postBrowser.SendAsync(this.Client, request);
        this._lastFormPostResponse = response;
        await testBase.RecordAsync(response);

        if (response.Headers.Location is { } loc)
        {
            var q = loc.IsAbsoluteUri ? loc.Query : (loc.OriginalString.Contains('?') ? loc.OriginalString[loc.OriginalString.IndexOf('?')..] : string.Empty);
            if (QueryHelpers.ParseQuery(q).TryGetValue("ticket", out var ticket))
            {
                this._lastCompleteTicket = ticket.ToString();
            }
        }

        this._currentEmail = this.Idp.User.Email ?? this._currentEmail;
    }

    private async Task FollowCompleteGetAsync(Browser browser)
    {
        var location = this._lastFormPostResponse!.Headers.Location!;
        var response = await browser.GetAsync(this.Client, location);
        await testBase.RecordAsync(response);

        if (SessionCookieOf(response) is { } cookie)
        {
            scenarioContext.Set(cookie, "socialSessionCookie");
        }

        if (response.Headers.Location is { Query.Length: > 0 } signupLocation
            && QueryHelpers.ParseQuery(signupLocation.Query).TryGetValue("ticket", out var signupTicket))
        {
            this._firstTicket = this._ticket;
            this._ticket = signupTicket;
        }

        if (response.Headers.Location is { Query.Length: > 0 } tfaLocation
            && QueryHelpers.ParseQuery(tfaLocation.Query).TryGetValue("challengeToken", out var token))
        {
            this._challengeToken = token;
        }
    }

    private Browser CreateCrossSitePostBrowser(Browser source)
    {
        var crossSite = new Browser(source.Ip, source.UserAgent);
        foreach (var pair in source.GetCookies().Where(kv => kv.Key.Contains("OpenIddict", StringComparison.Ordinal)))
        {
            crossSite.SetCookie($"{pair.Key}={pair.Value}");
        }

        return crossSite;
    }

    private static object? ParseClaimSpec(string spec) => spec.Trim() switch
    {
        "布林 true" => true,
        "布林 false" => false,
        "字串 \"true\"" => "true",
        "字串 \"false\"" => "false",
        "字串 \"invalid\"" => "invalid",
        "省略" => ClaimControl.Omit,
        _ => throw new InvalidOperationException($"未定義的宣稱規格：{spec}"),
    };
}
