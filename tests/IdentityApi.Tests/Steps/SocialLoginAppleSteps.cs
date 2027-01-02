using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using IdentityApi.Workers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Client;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

public partial class SocialLoginSteps
{
    private readonly List<string> _tempFiles = [];
    private readonly List<string> _injectedSecrets = [];
    private readonly List<Guid> _purgeTicketIds = [];
    private Microsoft.Extensions.Time.Testing.FakeTimeProvider? _applePurgeClock;
    private string? _lastCompleteTicket;
    private HttpResponseMessage? _lastFormPostResponse;

    private Microsoft.Extensions.Time.Testing.FakeTimeProvider ApplePurgeClock =>
        this._applePurgeClock ??= new(DateTimeOffset.UtcNow.AddDays(-40));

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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 測試暫存檔清理失敗不影響測試結果
            }
        }
    }

    [Given("^初始化測試伺服器，並停用社群登入提供者 \"apple\"$")]
    public async Task Given停用Apple()
    {
        await testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add("apple");
            factory.Settings["Social:Apple:Enabled"] = "false";
        });
    }

    [Given("^初始化測試伺服器，並以 PrivateKeyFile 啟用社群登入提供者 \"apple\"$")]
    public async Task Given以PrivateKeyFile啟用Apple()
    {
        await testBase.StartAsync(factory =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"apple-test-{Guid.NewGuid():N}.p8");
            File.WriteAllText(path, factory.ApplePrivateKeyPem);
            this._tempFiles.Add(path);
            this._injectedSecrets.Add(factory.ApplePrivateKeyPem);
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
            var literal = factory.ApplePrivateKeyPem.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
            this._injectedSecrets.Add(factory.ApplePrivateKeyPem);
            this._injectedSecrets.Add(literal);
            factory.SocialProviders.Add("apple");
            factory.Settings["Social:Apple:PrivateKey"] = literal;
        });
    }

    [Given("^初始化測試伺服器，並以無效的 Apple 設定啟用：(.+)$")]
    public async Task Given以無效Apple設定啟用(string invalidCase)
    {
        await testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add("apple");
            this._injectedSecrets.Add(factory.ApplePrivateKeyPem);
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
                    this._injectedSecrets.Add("not-a-valid-pkcs8-pem");
                    break;
                case "RSA 私鑰而非 ECDSA P-256":
                    using (var rsa = RSA.Create(2048))
                    {
                        var rsaPem = rsa.ExportPkcs8PrivateKeyPem();
                        factory.Settings["Social:Apple:PrivateKey"] = rsaPem;
                        this._injectedSecrets.Add(rsaPem);
                    }
                    break;
                case "ECDSA P-384 私鑰而非 P-256":
                    using (var ecdsa384 = ECDsa.Create(ECCurve.NamedCurves.nistP384))
                    {
                        var p384Pem = ecdsa384.ExportPkcs8PrivateKeyPem();
                        factory.Settings["Social:Apple:PrivateKey"] = p384Pem;
                        this._injectedSecrets.Add(p384Pem);
                    }
                    break;
                case "ECDSA secp256k1（256 位元但非 P-256）私鑰":
                    using (var ecdsa256k1 = ECDsa.Create(ECCurve.CreateFromFriendlyName("secp256k1")))
                    {
                        var secp256k1Pem = ecdsa256k1.ExportPkcs8PrivateKeyPem();
                        factory.Settings["Social:Apple:PrivateKey"] = secp256k1Pem;
                        this._injectedSecrets.Add(secp256k1Pem);
                    }
                    break;
                case "Issuer 格式無效（非 URI）":
                    factory.Settings["Social:Apple:Issuer"] = "not-a-valid-uri";
                    break;
                case "Issuer 非 http 或 https 協定":
                    factory.Settings["Social:Apple:Issuer"] = "ftp://appleid.apple.com";
                    break;
                case "PrivateKeyFile 指向不存在的檔案，即使同時設有有效 PrivateKey":
                    factory.Settings["Social:Apple:PrivateKeyFile"] = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.p8");
                    break;
                case "PrivateKeyFile 內容無效，即使同時設有有效 PrivateKey":
                    var invalidPath = Path.Combine(Path.GetTempPath(), $"apple-invalid-{Guid.NewGuid():N}.p8");
                    File.WriteAllText(invalidPath, "corrupted-p8-content");
                    this._tempFiles.Add(invalidPath);
                    this._injectedSecrets.Add("corrupted-p8-content");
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
        var sensitiveNeedles = new List<string> { "BEGIN PRIVATE KEY" };
        foreach (var secret in this._injectedSecrets.Append(testBase.Factory.ApplePrivateKeyPem))
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                sensitiveNeedles.Add(secret);
                sensitiveNeedles.AddRange(
                    secret.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(line => !line.StartsWith("-----", StringComparison.Ordinal) && line.Length >= 8));
            }
        }

        Assert.All(testBase.Factory.Logs, entry =>
        {
            foreach (var needle in sensitiveNeedles)
            {
                Assert.False(entry.ContainsText(needle));
            }
        });
    }

    [Then("^啟動日誌應包含 Apple 設定無效的警告$")]
    public void Then啟動日誌應包含Apple警告()
    {
        Assert.Contains(testBase.Factory.Logs, entry =>
            entry.Level == LogLevel.Warning && entry.ContainsText("Apple"));
    }

    [Then("^啟動日誌不應包含 Apple 設定警告$")]
    public void Then啟動日誌不應包含Apple警告()
    {
        Assert.DoesNotContain(testBase.Factory.Logs, entry =>
            entry.Level == LogLevel.Warning && entry.ContainsText("Apple"));
    }

    [When("^已登入會員呼叫 Apple 綁定端點$")]
    public async Task When已登入會員呼叫Apple綁定()
    {
        var email = $"apple-link-check-{Guid.NewGuid():N}@example.com";
        await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, "P@ssw0rd2026!");
        var loginResp = await this.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "P@ssw0rd2026!" });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var cookie = SessionCookieOf(loginResp)!;
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/social-identities/apple/link");
        req.Headers.Add("Cookie", cookie);
        await testBase.SendAndRecordAsync(req, this.Client);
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

    [Given("^假提供者的 Apple 使用者為 sub \"([^\"]*)\"、email \"([^\"]*)\"、name \"([^\"]*)\"、email_verified 為 (.+)、is_private_email 為 (.+)$")]
    public void Given假提供者Apple使用者含Name(string subject, string email, string name, string emailVerifiedSpec, string isPrivateSpec)
    {
        this.Idp.User = new FakeUser(subject, email, true, name);
        this.Idp.EmailVerifiedClaim = ParseClaimSpec(emailVerifiedSpec);
        this.Idp.IsPrivateEmailClaim = ParseClaimSpec(isPrivateSpec);
        this._currentEmail = email;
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

    [When("^瀏覽器直接以 GET 呼叫 Apple 回呼端點$")]
    public async Task When直接以GET呼叫Apple回呼()
    {
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, new Uri("/api/v1/auth/external/apple/callback?code=fake&state=fake", UriKind.Relative)));
    }

    [When("^瀏覽器直接以 GET 呼叫 \"([^\"]*)\" 回呼端點$")]
    public async Task When直接以GET呼叫指定提供者回呼(string provider)
    {
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, new Uri($"/api/v1/auth/external/{provider}/callback?code=fake&state=fake", UriKind.Relative)));
    }

    [When("^瀏覽器直接以 POST 呼叫 \"([^\"]*)\" 回呼端點$")]
    public async Task When直接以POST呼叫指定提供者回呼(string provider)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/auth/external/{provider}/callback")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "fake", ["state"] = "fake" }),
        };
        await testBase.SendAndRecordAsync(request, this.Client);
    }

    [Then("^回應不應包含 Referrer-Policy \"([^\"]*)\" 標頭$")]
    public void Then回應不應包含ReferrerPolicy(string forbiddenValue)
    {
        var response = testBase.LastResponse!;
        if (response.Headers.TryGetValues("Referrer-Policy", out var values))
        {
            Assert.DoesNotContain(forbiddenValue, values, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Then("^回應應為包含 traceId 的 Problem Details$")]
    public async Task Then回應為包含TraceId的ProblemDetails()
    {
        var response = testBase.LastResponse!;
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert.True(
            doc.RootElement.TryGetProperty("traceId", out var traceIdProp)
                && !string.IsNullOrWhiteSpace(traceIdProp.GetString()),
            $"預期 ProblemDetails 包含 traceId，實際：{body}");
    }

    [When("^瀏覽器以偽造的完成票證 \"([^\"]*)\" 呼叫 Apple 完成端點$")]
    public async Task When偽造票證呼叫完成端點(string fakeTicket)
    {
        var url = new Uri($"/api/v1/auth/external/apple/callback/complete?ticket={Uri.EscapeDataString(fakeTicket)}", UriKind.Relative);
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, url));
    }

    [When("^瀏覽器以空票證呼叫 Apple 完成端點$")]
    public async Task When空票證呼叫完成端點()
    {
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, new Uri("/api/v1/auth/external/apple/callback/complete?ticket=", UriKind.Relative)));
    }

    [When("^瀏覽器不帶 ticket 參數呼叫 Apple 完成端點$")]
    public async Task When省略票證呼叫完成端點()
    {
        await testBase.RecordAsync(await this.NewBrowser().GetAsync(this.Client, new Uri("/api/v1/auth/external/apple/callback/complete", UriKind.Relative)));
    }

    [When("^(\\d+) 個瀏覽器同時以剛才的 Apple 完成票證呼叫完成端點$")]
    public async Task When併發呼叫完成端點(int count)
    {
        var url = new Uri($"/api/v1/auth/external/apple/callback/complete?ticket={Uri.EscapeDataString(this._lastCompleteTicket!)}", UriKind.Relative);
        var tasks = Enumerable.Range(0, count).Select(_ => this.FreshBrowser().GetAsync(this.Client, url));
        var responses = await Task.WhenAll(tasks);
        scenarioContext.Set(responses, "concurrentCompleteResponses");
    }

    [Then("^恰有 1 個請求導向 \"([^\"]*)\" 並發行 Session Cookie，其餘全部導向 \"([^\"]*)\" 且不發 Cookie$")]
    public void Then併發完成結果(string successLocation, string failureLocation)
    {
        var responses = scenarioContext.Get<HttpResponseMessage[]>("concurrentCompleteResponses");
        var succeeded = responses.Where(r => r.Headers.Location?.ToString() == successLocation && SessionCookieOf(r) is not null).ToList();
        var failed = responses.Where(r => r.Headers.Location?.ToString() == failureLocation && SessionCookieOf(r) is null).ToList();
        Assert.Single(succeeded);
        Assert.Equal(responses.Length - 1, failed.Count);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Found, r.StatusCode));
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
        var startPath = "/api/v1/member/social-identities/apple/link" + (returnUrl == "(無)" ? string.Empty : $"?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var startResponse = await browser.GetAsync(this.Client, new Uri(startPath, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Found, startResponse.StatusCode);

        var (redirectUri, formFields) = this.Idp.AuthorizeFormPost(startResponse.Headers.Location!, consent: false);
        var crossSiteBrowser = this.CreateCrossSitePostBrowser(browser);
        var postRequest = new HttpRequestMessage(HttpMethod.Post, redirectUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        await testBase.RecordAsync(await crossSiteBrowser.SendAsync(this.Client, postRequest));
    }

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"apple\"，returnUrl 為 \"([^\"]*)\"，跨站 form_post 取得完成票證後改以 Session \"([^\"]*)\" 呼叫完成端點$")]
    public async Task When跨站綁定換人呼叫完成端點(string session, string returnUrl, string otherSession)
    {
        var browser = this.FreshBrowser();
        browser.SetCookie(this._sessions[session]);
        var startPath = $"/api/v1/member/social-identities/apple/link?returnUrl={Uri.EscapeDataString(returnUrl)}";
        var startResponse = await browser.GetAsync(this.Client, new Uri(startPath, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Found, startResponse.StatusCode);

        var (redirectUri, formFields) = this.Idp.AuthorizeFormPost(startResponse.Headers.Location!, consent: true);
        var crossSiteBrowser = this.CreateCrossSitePostBrowser(browser);
        var postResponse = await crossSiteBrowser.SendAsync(this.Client, new HttpRequestMessage(HttpMethod.Post, redirectUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        });
        Assert.Equal(HttpStatusCode.SeeOther, postResponse.StatusCode);

        var otherBrowser = this.FreshBrowser();
        otherBrowser.SetCookie(this._sessions[otherSession]);
        await testBase.RecordAsync(await otherBrowser.GetAsync(this.Client, postResponse.Headers.Location!));
    }

    [When("^以 Session \"([^\"]*)\" 呼叫 Apple 綁定端點且 returnUrl 為 \"([^\"]*)\"$")]
    public Task When以Session呼叫Apple綁定含ReturnUrl(string session, string returnUrl) =>
        this.SessionSendAsync(session, HttpMethod.Get, $"/api/v1/member/social-identities/apple/link?returnUrl={Uri.EscapeDataString(returnUrl)}", null);

    [Then("^資料庫不應建立任何 Apple 完成票證$")]
    public async Task Then不應建立完成票證()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var count = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM social_callback_tickets WHERE provider = 'apple' AND subject = {0}", this.Idp.User.Subject)
            .SingleAsync();
        Assert.Equal(0, count);
    }

    [Given("^資料庫中存在已過期、已核銷與尚有效的 Apple 完成票證$")]
    public async Task Given資料庫存在三種完成票證()
    {
        var now = this.ApplePurgeClock.GetUtcNow();
        var expiredId = Guid.NewGuid();
        var consumedId = Guid.NewGuid();
        var validId = Guid.NewGuid();
        this._purgeTicketIds.Clear();
        this._purgeTicketIds.AddRange([expiredId, consumedId, validId]);

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO social_callback_tickets (id, token_hash, provider, subject, email, email_verified, is_private_email, name, return_url, link_member_id, expires_at, consumed_at, created_at)
            VALUES
                ({expiredId}, {Guid.NewGuid().ToString("N")}, 'apple', 'purge-exp', 'p1@example.com', true, false, NULL, NULL, NULL, {now.AddMinutes(-5)}, NULL, {now.AddMinutes(-7)}),
                ({consumedId}, {Guid.NewGuid().ToString("N")}, 'apple', 'purge-con', 'p2@example.com', true, false, NULL, NULL, NULL, {now.AddMinutes(2)}, {now.AddMinutes(-1)}, {now.AddMinutes(-2)}),
                ({validId}, {Guid.NewGuid().ToString("N")}, 'apple', 'purge-val', 'p3@example.com', true, false, NULL, NULL, NULL, {now.AddDays(10)}, NULL, {now})
            """);
    }

    [When("^執行過期資料清除作業清除 Apple 完成票證$")]
    public async Task When執行清除Apple完成票證()
    {
        var worker = new ExpiredRecordPurgeWorker(
            testBase.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            this.ApplePurgeClock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ExpiredRecordPurgeWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            for (var cycle = 0; cycle < 30; cycle++)
            {
                this.ApplePurgeClock.Advance(ExpiredRecordPurgeWorker.Interval + TimeSpan.FromMinutes(1));
                await Task.Delay(100);
                using var scope = testBase.Factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                var expiredOrConsumedRemain = await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM social_callback_tickets WHERE id IN ({0}, {1})", this._purgeTicketIds[0], this._purgeTicketIds[1])
                    .SingleAsync();
                if (expiredOrConsumedRemain == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Then("^已過期與已核銷的 Apple 完成票證應已清除，尚有效的票證應保留$")]
    public async Task Then驗證Apple完成票證清除結果()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var purgedRemain = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM social_callback_tickets WHERE id IN ({0}, {1})", this._purgeTicketIds[0], this._purgeTicketIds[1])
            .SingleAsync();
        var validRemain = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM social_callback_tickets WHERE id = {0}", this._purgeTicketIds[2])
            .SingleAsync();
        Assert.Equal(0, purgedRemain);
        Assert.Equal(1, validRemain);
    }

    [Then("^假提供者應已驗證過 ES256 client_secret JWT$")]
    public void Then驗證ES256ClientSecret()
    {
        Assert.False(string.IsNullOrEmpty(this.Idp.LastClientSecretJwt));
        Assert.True(this.Idp.TokenRequestCount >= 1);
    }

    [Then("^假提供者不應驗證過 ES256 client_secret JWT$")]
    public void Then不應驗證ES256ClientSecret()
    {
        Assert.True(string.IsNullOrEmpty(this.Idp.LastClientSecretJwt));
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
        Assert.True(this._lastCompleteTicket!.Length >= 43, $"完成票證長度應至少為 256-bit（>= 43 字元），實際為 {this._lastCompleteTicket.Length}");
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
