extern alias admin;
extern alias developer;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using admin::AdminApi.Infrastructure;
using AuthShared;
using developer::DeveloperApi.Entities;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Tests.Steps;

[Binding]
public class MemberSuspensionSteps(PostgreSqlTestBase testBase, FirstAdminSetupSteps setup, AdministratorSteps adminSteps)
{
    private const string Password = "P@ssw0rd2026!";
    private const string WrongPassword = "Wrong@pass2026!";
    private const string BaseUrl = "/api/v1/admin/members";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    private readonly Dictionary<string, (Guid AppId, string ClientId, List<Guid> ApiKeyIds)> _apps = [];
    private readonly List<(string Cookie, string TrustedCookie)> _bobDevices = [];
    private readonly List<Task<HttpResponseMessage>> _concurrentTasks = [];
    private readonly List<int> _concurrentStatuses = [];
    private readonly List<string> _concurrentErrorTypes = [];
    private string? _bobRefreshToken;
    private string? _bobTwoFactorChallengeToken;
    private string? _bobResetToken;
    private string? _bobEmailChangeToken;
    private string? _thirdPartyClientId;
    private NpgsqlConnection? _lockConn;

    [AfterScenario("member-suspension", Order = 0)]
    public async Task CleanupAsync()
    {
        if (this._lockConn is not null)
        {
            await this._lockConn.DisposeAsync();
            this._lockConn = null;
        }
    }

    // ---- 資料準備 ----

    [Given("初始設定資料庫有一位已停權會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task Given已停權會員(string email, string password) =>
        setup.SeedAsync(email, password, MemberStatus.Suspended, MemberRoles.Member);

    [Given("初始設定資料庫有一位員工會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task Given員工會員(string email, string password) =>
        setup.SeedAsync(email, password, MemberStatus.Active, MemberRoles.Employee);

    [Given("初始設定資料庫有一位 LDAP 來源管理員 \"([^\"]*)\"")]
    public Task GivenLdap管理員(string email) =>
        setup.SeedAsync(email, null, MemberStatus.Active, MemberRoles.Admin, AuthSources.Ldap);

    [Given("測試伺服器已啟用 Google 社群登入")]
    public async Task Given啟用Google社群登入()
    {
        await testBase.StopAsync();
        await testBase.StartAsync(factory => factory.SocialProviders.Add("google"), setup.ConnectionString);
    }

    [Given("會員 \"([^\"]*)\" 已啟用 Authenticator 二階段驗證")]
    public Task Given會員啟用2FA(string email) => this.EnableTotpAsync(email);

    [Given("會員 \"([^\"]*)\" 已啟用 Authenticator 二階段驗證並綁定 Google 社群帳號")]
    public async Task Given會員啟用2FA並綁定Google(string email) =>
        await this.EnableTotpAndLinkGoogleAsync(email);

    [Given("會員 \"([^\"]*)\" 停權前以 Google 社群登入成功")]
    public async Task Given停權前Google登入成功(string email)
    {
        await this.TriggerGoogleLoginAsync(email);
        var status = (int)testBase.LastResponse!.StatusCode;
        Assert.InRange(status, 300, 399);
        var location = testBase.LastResponse.Headers.Location?.ToString() ?? string.Empty;
        Assert.DoesNotContain("code=suspended", location, StringComparison.Ordinal);
    }

    [Given("會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 與第二因子在兩台裝置登入並皆設為信任裝置")]
    public async Task Given兩台裝置登入並信任(string email, string password)
    {
        for (var i = 0; i < 2; i++)
        {
            var (cookie, trustedCookie) = await this.LoginWithTotpAndTrustAsync(email, password);
            this._bobDevices.Add((cookie, trustedCookie));
        }
    }

    [Given("會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 與第二因子登入並設為信任裝置")]
    public async Task Given一台裝置登入並信任(string email, string password)
    {
        var (cookie, trustedCookie) = await this.LoginWithTotpAndTrustAsync(email, password);
        this._bobDevices.Add((cookie, trustedCookie));
    }

    [Given("會員 \"([^\"]*)\" 已授權第三方應用取得 Access Token 與 Refresh Token")]
    public async Task Given授權第三方應用(string email) =>
        await this.SeedThirdPartyOAuthAsync(email);

    [Given("會員 \"([^\"]*)\" 有待驗證的二階段登入票證、未使用的重設密碼權杖與 Email 變更權杖")]
    public async Task Given待驗證與未用權杖(string email) =>
        await this.SeedPendingTokensAsync(email);

    [Given("會員 \"([^\"]*)\" 擁有應用專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"，含 (\\d+) 把 API Key、1 個 OAuth Client 與其他會員的 (\\d+) 筆授權及 (\\d+) 個 Token")]
    public Task Given應用專案含Client與他人授權(string owner, string appName, string status, int apiKeyCount, int otherAuthCount, int otherTokenCount) =>
        this.SeedAppAsync(owner, appName, status, apiKeyCount, withOAuthClient: true, otherAuthCount, otherTokenCount);

    [Given("會員 \"([^\"]*)\" 擁有應用專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"，含 (\\d+) 把 API Key 且尚未建立 OAuth Client")]
    public Task Given應用專案無Client(string owner, string appName, string status, int apiKeyCount) =>
        this.SeedAppAsync(owner, appName, status, apiKeyCount, withOAuthClient: false, 0, 0);

    [Given("會員 \"([^\"]*)\" 擁有應用專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"，含 (\\d+) 把 API Key")]
    public Task Given應用專案含Key(string owner, string appName, string status, int apiKeyCount) =>
        this.SeedAppAsync(owner, appName, status, apiKeyCount, withOAuthClient: false, 0, 0);

    [Given("會員 \"([^\"]*)\" 擁有應用專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"")]
    public Task Given應用專案(string owner, string appName, string status) =>
        this.SeedAppAsync(owner, appName, status, 0, withOAuthClient: false, 0, 0);

    [Given("developer_applications 資料表已不存在")]
    public Task GivenDeveloperTablesNotExist() =>
        FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, "drop table if exists developer_api_keys; drop table if exists developer_applications cascade;");

    [Given("超級管理員 \"([^\"]*)\" 已撤銷 \"([^\"]*)\" 的管理員身分")]
    public async Task Given已撤銷管理員(string actor, string target)
    {
        var targetMember = await setup.MemberAsync(target);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/administrators/revocations")
        {
            Content = JsonContent.Create(new { memberId = targetMember.Id, currentPassword = Password }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        await testBase.SendAndRecordAsync(request);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("管理員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 停權 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public async Task Given已停權(string actor, string password, string target, string reason)
    {
        await this.When停權(actor, password, target, reason);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    // ---- 操作 ----

    [When("以 (.*) 呼叫會員管理端點 \"([^\"]*)\"")]
    public async Task When呼叫端點(string caller, string endpoint)
    {
        var bobId = (await setup.MemberAsync("bob@1111.com.tw")).Id;
        var suspendedId = (await setup.MemberAsync("suspended@1111.com.tw")).Id;
        var request = endpoint switch
        {
            "搜尋" => new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}?email=bob@1111.com.tw"),
            "停權" => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/suspensions")
            {
                Content = JsonContent.Create(new { memberId = bobId, currentPassword = Password, reason = "測試" }),
            },
            "復權" => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/reinstatements")
            {
                Content = JsonContent.Create(new { memberId = suspendedId, currentPassword = Password, reason = "測試" }),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "未知端點"),
        };

        const string amy = "amy@1111.com.tw";
        string? token = null;
        switch (caller)
        {
            case "未帶任何憑證":
                break;
            case "管理員的 Session Cookie":
                var loginResp = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email = amy, password = Password, returnUrl = (string?)null });
                Assert.Equal(200, (int)loginResp.StatusCode);
                var cookie = string.Join("; ", loginResp.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]));
                request.Headers.Add("Cookie", cookie);
                break;
            case "一般會員的 Access Token":
                token = await this.TokenAsync("bob@1111.com.tw");
                break;
            case "employee 的 Access Token":
                await setup.SeedAsync("emp-caller@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Employee);
                token = await this.TokenAsync("emp-caller@1111.com.tw");
                break;
            case "缺少 admin_api 範疇的管理員 Token":
                token = await this.TokenAsync(amy, scope: "openid profile");
                break;
            case "沒有 sid 的管理員 Token":
                token = await this.TokenAsync(amy, withSession: false);
                break;
            case "role claim 為 member 但資料庫為 admin":
                token = await this.TokenAsync(amy, role: MemberRoles.Member);
                break;
            case "資料庫已撤銷為 member 的管理員 Token":
                await setup.SeedAsync("revoked-admin@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Member);
                token = await this.TokenAsync("revoked-admin@1111.com.tw", role: MemberRoles.Admin);
                break;
            case "已停權管理員的 Token":
                await setup.SeedAsync("suspended-admin@1111.com.tw", Password, MemberStatus.Suspended, MemberRoles.Admin);
                token = await this.TokenAsync("suspended-admin@1111.com.tw");
                break;
            case "未啟用二階段驗證的超級管理員 Token":
                await setup.SeedAsync("nofactor-sa@1111.com.tw", Password, MemberStatus.Active, MemberRoles.SuperAdmin);
                token = await this.TokenAsync("nofactor-sa@1111.com.tw");
                break;
            case "sub 不是會員識別碼的 Token":
                token = TestJwtIssuer.CreateWithSubject("demo-client", "admin_api", role: MemberRoles.Admin);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caller), caller, "未知呼叫者");
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        await testBase.SendAndRecordAsync(request);
    }

    [When("管理員 \"([^\"]*)\" 以 Email \"([^\"]*)\" 搜尋會員")]
    public async Task When搜尋會員(string actor, string email)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}?email={Uri.EscapeDataString(email)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        await testBase.SendAndRecordAsync(request);
    }

    [When("管理員 \"([^\"]*)\" 以原始參數 \"([^\"]*)\" 搜尋會員")]
    public async Task When以原始參數搜尋會員(string actor, string rawEmail)
    {
        var url = string.IsNullOrEmpty(rawEmail) ? BaseUrl : $"{BaseUrl}?email={Uri.EscapeDataString(rawEmail)}";
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        await testBase.SendAndRecordAsync(request);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 停權 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When停權(string actor, string password, string target, string reason)
    {
        var resolvedReason = reason switch
        {
            "僅空白字元" => "   ",
            "超過500字" => new string('a', 501),
            _ => reason,
        };
        return this.SendSuspensionAsync(actor, password, target, resolvedReason, clientIp: null);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 經由反向代理以密碼 \"([^\"]*)\" 停權 \"([^\"]*)\"，原因 \"([^\"]*)\"，客戶端 IP 為 \"([^\"]*)\"$")]
    public Task When經由Proxy停權(string actor, string password, string target, string reason, string ip) =>
        this.SendSuspensionAsync(actor, password, target, reason, ip);

    [When("^(?:超級)?管理員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 復權 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When復權(string actor, string password, string target, string reason) =>
        this.SendReinstatementAsync(actor, password, target, reason, clientIp: null);

    [When("^(?:超級)?管理員 \"([^\"]*)\" 經由反向代理以密碼 \"([^\"]*)\" 復權 \"([^\"]*)\"，原因 \"([^\"]*)\"，客戶端 IP 為 \"([^\"]*)\"$")]
    public Task When經由Proxy復權(string actor, string password, string target, string reason, string ip) =>
        this.SendReinstatementAsync(actor, password, target, reason, ip);

    [When("管理員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 停權不存在的會員，原因 \"([^\"]*)\"")]
    public async Task When停權不存在會員(string actor, string password, string reason)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/suspensions")
        {
            Content = JsonContent.Create(new { memberId = Guid.NewGuid(), currentPassword = password, reason }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        await testBase.SendAndRecordAsync(request);
    }

    [When("管理員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 復權不存在的會員，原因 \"([^\"]*)\"")]
    public async Task When復權不存在會員(string actor, string password, string reason)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/reinstatements")
        {
            Content = JsonContent.Create(new { memberId = Guid.NewGuid(), currentPassword = password, reason }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        await testBase.SendAndRecordAsync(request);
    }

    [When("管理員 \"([^\"]*)\" 再以錯誤密碼(停權|復權) \"([^\"]*)\" (\\d+) 次")]
    public async Task When再以錯誤密碼(string actor, string action, string target, int times)
    {
        for (var i = 0; i < times; i++)
        {
            if (action == "停權")
            {
                await this.When停權(actor, WrongPassword, target, "測試");
            }
            else
            {
                await this.When復權(actor, WrongPassword, target, "測試");
            }
        }
    }

    [When("^連續 (\\d+) 次送出(對已停權會員的停權請求|對啟用中會員的復權請求)$")]
    public async Task When連續送出限流請求(int times, string kind)
    {
        for (var i = 0; i < times; i++)
        {
            if (kind == "對已停權會員的停權請求")
            {
                await this.When停權("amy@1111.com.tw", Password, "bob@1111.com.tw", "測試");
            }
            else
            {
                await this.When復權("amy@1111.com.tw", Password, "bob@1111.com.tw", "測試");
            }

            setup._statuses.Add((int)testBase.LastResponse!.StatusCode);
        }
    }

    [When("會員 \"([^\"]*)\" 嘗試以密碼 \"([^\"]*)\" 登入")]
    public async Task When嘗試密碼登入(string email, string password)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password, returnUrl = (string?)null }),
        };
        await testBase.SendAndRecordAsync(request);
    }

    [When("會員 \"([^\"]*)\" 嘗試以 Google 社群登入")]
    public Task When嘗試Google登入(string email) => this.TriggerGoogleLoginAsync(email);

    [When("會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入")]
    public async Task When密碼登入(string email, string password) =>
        await this.When嘗試密碼登入(email, password);

    [When("管理員 \"([^\"]*)\" 送出停權 \"([^\"]*)\"")]
    public async Task When非同步送出停權(string actor, string target)
    {
        var targetMember = await setup.MemberAsync(target);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/suspensions")
        {
            Content = JsonContent.Create(new { memberId = targetMember.Id, currentPassword = Password, reason = "測試" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        this._concurrentTasks.Add(testBase.Client.SendAsync(request));
    }

    [When("管理員 \"([^\"]*)\" 與超級管理員 \"([^\"]*)\" 送出停權 \"([^\"]*)\"")]
    public async Task When兩人同時送出停權(string first, string second, string target)
    {
        await this.When非同步送出停權(first, target);
        await this.When非同步送出停權(second, target);
    }

    [When("(\\d+) 個請求在等鎖時把 \"([^\"]*)\" 改為 member 後放開")]
    public async Task When改為member後放開(int waiting, string email)
    {
        await this.WaitForAdvisoryWaitersAsync(waiting);
        await FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, $"update members set role = 'member' where email = '{email}'");
        await this.ReleaseLockAndCollectAsync();
    }

    [When("(\\d+) 個請求在等鎖時把對象 \"([^\"]*)\" 改為 admin 後放開")]
    public async Task When對象改為admin後放開(int waiting, string email)
    {
        await this.WaitForAdvisoryWaitersAsync(waiting);
        await FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, $"update members set role = 'admin' where email = '{email}'");
        await this.ReleaseLockAndCollectAsync();
    }

    [When("等到 (\\d+) 個請求在等鎖後放開並收集停權結果")]
    public async Task When放開並收集(int waiting)
    {
        await this.WaitForAdvisoryWaitersAsync(waiting);
        await this.ReleaseLockAndCollectAsync();
    }

    // ---- 斷言 ----

    [Then("會員 \"([^\"]*)\" 的狀態應為 \"([^\"]*)\"")]
    public async Task Then會員狀態(string email, string expected) =>
        Assert.Equal(Enum.Parse<MemberStatus>(expected), (await setup.MemberAsync(email)).Status);

    [Then("回應的會員狀態應為 \"([^\"]*)\"")]
    public async Task Then回應會員狀態(string expected)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        Assert.Equal(expected, body.GetProperty("member").GetProperty("status").GetString());
    }

    [Then("會員搜尋結果應恰有 (\\d+) 筆 \"([^\"]*)\"，狀態為 \"([^\"]*)\" 且 role 為 \"([^\"]*)\"")]
    public async Task Then搜尋結果恰有一筆(int count, string email, string status, string role)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        var items = body.GetProperty("items");
        Assert.Equal(count, items.GetArrayLength());
        var item = items[0];
        Assert.Equal(email, item.GetProperty("email").GetString());
        Assert.Equal(status, item.GetProperty("status").GetString());
        Assert.Equal(role, item.GetProperty("role").GetString());
    }

    [Then("會員搜尋結果應恰有 (\\d+) 筆")]
    public async Task Then搜尋結果筆數(int count)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        Assert.Equal(count, body.GetProperty("items").GetArrayLength());
    }

    [Then("會員搜尋結果應為空")]
    public Task Then搜尋結果為空() => this.Then搜尋結果筆數(0);

    [Then("會員搜尋結果第 1 筆的 authSource 應為 \"([^\"]*)\"")]
    public async Task Then搜尋結果AuthSource(string expected)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        Assert.Equal(expected, body.GetProperty("items")[0].GetProperty("authSource").GetString());
    }

    [Then("會員搜尋結果每筆只含規格定義的八個欄位")]
    public async Task Then搜尋結果八個欄位()
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        string[] expected = ["memberId", "email", "displayName", "status", "role", "authSource", "isAdministrator", "createdAt"];
        foreach (var item in body.GetProperty("items").EnumerateArray())
        {
            var actual = item.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
            Assert.Equal(expected.OrderBy(n => n).ToArray(), actual);
        }
    }

    [Then("兩台裝置的登入與信任裝置皆已失效")]
    public async Task Then兩台裝置與信任裝置失效()
    {
        foreach (var (cookie, trustedCookie) in this._bobDevices)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
            req.Headers.Add("Cookie", cookie);
            Assert.Equal(401, (int)(await testBase.Client.SendAsync(req)).StatusCode);
        }

        await using var db = setup.Db();
        var bobId = setup._seeded["bob@1111.com.tw"].Id;
        Assert.Equal(0, await db.TrustedDevices.CountAsync(d => d.MemberId == bobId));
    }

    [Then("兩台裝置停權前的登入皆仍無效")]
    public async Task Then舊登入仍無效()
    {
        var cookies = this._bobDevices.Select(d => d.Cookie).Concat(setup._devices.Select(d => d.Cookie)).ToList();
        Assert.NotEmpty(cookies);
        foreach (var cookie in cookies)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
            req.Headers.Add("Cookie", cookie);
            Assert.Equal(401, (int)(await testBase.Client.SendAsync(req)).StatusCode);
        }
    }

    [Then("會員 \"([^\"]*)\" 的登入與信任裝置仍然有效")]
    public async Task Then登入與信任裝置仍有效(string email)
    {
        foreach (var (cookie, _) in this._bobDevices)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
            req.Headers.Add("Cookie", cookie);
            Assert.Equal(200, (int)(await testBase.Client.SendAsync(req)).StatusCode);
        }

        await using var db = setup.Db();
        var memberId = (await setup.MemberAsync(email)).Id;
        Assert.True(await db.TrustedDevices.AnyAsync(d => d.MemberId == memberId));
    }

    [Then("會員 \"([^\"]*)\" 的所有第三方授權與 Token 皆已撤銷")]
    public async Task Then第三方授權與Token已撤銷(string email)
    {
        var memberId = (await setup.MemberAsync(email)).Id.ToString();
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        await foreach (var auth in authorizations.FindBySubjectAsync(memberId))
        {
            Assert.Equal(Statuses.Revoked, await authorizations.GetStatusAsync(auth));
        }

        await foreach (var tok in tokens.FindBySubjectAsync(memberId))
        {
            Assert.Equal(Statuses.Revoked, await tokens.GetStatusAsync(tok));
        }
    }

    [Then("會員 \"([^\"]*)\" 的第三方授權與 Token 仍然有效")]
    public async Task Then第三方授權與Token仍有效(string email)
    {
        var memberId = (await setup.MemberAsync(email)).Id.ToString();
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        var validAuths = 0;
        await foreach (var auth in authorizations.FindBySubjectAsync(memberId))
        {
            if (await authorizations.GetStatusAsync(auth) == Statuses.Valid) validAuths++;
        }

        var validTokens = 0;
        await foreach (var tok in tokens.FindBySubjectAsync(memberId))
        {
            if (await tokens.GetStatusAsync(tok) == Statuses.Valid) validTokens++;
        }

        Assert.True(validAuths > 0);
        Assert.True(validTokens > 0);
    }

    [Then("會員 \"([^\"]*)\" 停權前的 Refresh Token 仍無法換票")]
    public async Task Then舊RefreshToken無法換票(string email)
    {
        var resp = await testBase.Client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = this._bobRefreshToken!,
            ["client_id"] = this._thirdPartyClientId!,
        }));
        Assert.Equal(400, (int)resp.StatusCode);
    }

    [Then("會員 \"([^\"]*)\" 的待驗證二階段登入票證、重設密碼權杖與 Email 變更權杖皆已失效")]
    public async Task Then待驗證與未用權杖失效(string email)
    {
        var member = await setup.MemberAsync(email);
        await using var db = setup.Db();
        Assert.Equal(0, await db.VerificationTokens.CountAsync(t => t.MemberId == member.Id && t.UsedAt == null));
    }

    [Given("應用專案資料表拒絕更新")]
    public Task Given應用專案拒絕更新() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, """
        create function reject_application_update() returns trigger language plpgsql as $$ begin raise exception 'application update rejected'; end $$;
        create trigger reject_application_update before update on developer_applications for each row execute function reject_application_update();
        """);

    [Then("稽核紀錄應有 (\\d+) 筆 \"([^\"]*)\"，操作者 \"([^\"]*)\"、對象 \"([^\"]*)\"、狀態由 \"([^\"]*)\" 變為 \"([^\"]*)\"、客戶端 IP 為 \"([^\"]*)\"")]
    public async Task Then稽核紀錄含IP(int count, string action, string actor, string target, string before, string after, string ip)
    {
        var logs = (await setup.AuditLogsAsync()).Where(l => l.Action == action).ToList();
        Assert.Equal(count, logs.Count);
        var log = logs[0];
        Assert.Equal((await setup.MemberAsync(actor)).Id, log.ActorMemberId);
        Assert.Equal((await setup.MemberAsync(target)).Id.ToString(), log.TargetId);
        Assert.Equal(ip, log.ClientIp);
        Assert.Equal(before, JsonDocument.Parse(log.BeforeJson!).RootElement.GetProperty("status").GetString());
        Assert.Equal(after, JsonDocument.Parse(log.AfterJson!).RootElement.GetProperty("status").GetString());
    }

    [Then("稽核紀錄應有 (\\d+) 筆 \"([^\"]*)\"，操作者 \"([^\"]*)\"、對象 \"([^\"]*)\"、狀態由 \"([^\"]*)\" 變為 \"([^\"]*)\"")]
    public async Task Then稽核紀錄(int count, string action, string actor, string target, string before, string after)
    {
        var logs = (await setup.AuditLogsAsync()).Where(l => l.Action == action).ToList();
        Assert.Equal(count, logs.Count);
        var log = logs[0];
        Assert.Equal((await setup.MemberAsync(actor)).Id, log.ActorMemberId);
        Assert.Equal((await setup.MemberAsync(target)).Id.ToString(), log.TargetId);
        Assert.Equal(before, JsonDocument.Parse(log.BeforeJson!).RootElement.GetProperty("status").GetString());
        Assert.Equal(after, JsonDocument.Parse(log.AfterJson!).RootElement.GetProperty("status").GetString());
    }

    [Then("稽核紀錄應有 (\\d+) 筆 \"([^\"]*)\"，details 註明連帶斷路應用數為 (\\d+)")]
    public async Task Then會員停權稽核斷路數(int count, string action, int appCount)
    {
        var logs = (await setup.AuditLogsAsync()).Where(l => l.Action == action).ToList();
        Assert.Equal(count, logs.Count);
        var details = JsonDocument.Parse(logs[0].DetailsJson!).RootElement;
        Assert.Equal(appCount, details.GetProperty("suspendedApplications").GetInt32());
    }

    [Then("該筆 \"([^\"]*)\" 稽核紀錄的 details 應包含 authSource \"([^\"]*)\"")]
    public async Task Then稽核紀錄Details含AuthSource(string action, string expectedAuthSource)
    {
        var logs = (await setup.AuditLogsAsync()).Where(l => l.Action == action).ToList();
        Assert.Single(logs);
        var details = JsonDocument.Parse(logs[0].DetailsJson!).RootElement;
        Assert.True(details.TryGetProperty("authSource", out var authSourceProp), $"稽核 {action} 的 details 缺少 authSource 欄位");
        Assert.Equal(expectedAuthSource, authSourceProp.GetString());
    }

    [Then("稽核紀錄應有 (\\d+) 筆 \"([^\"]*)\"，目標為 \"([^\"]*)\" 且 details 註明因會員停權及 \"([^\"]*)\" 識別碼")]
    public async Task Then應用斷路稽核(int count, string action, string appName, string ownerEmail)
    {
        var appId = this._apps[appName].AppId.ToString();
        var ownerId = (await setup.MemberAsync(ownerEmail)).Id.ToString();
        var logs = (await setup.AuditLogsAsync()).Where(l => l.Action == action && l.TargetId == appId).ToList();
        Assert.Equal(count, logs.Count);
        var details = JsonDocument.Parse(logs[0].DetailsJson!).RootElement;
        Assert.Equal(ownerId, details.GetProperty("suspendedMemberId").GetString());
    }

    [Then("應寄給 \"([^\"]*)\" 一封停權通知信，不含停權原因 \"([^\"]*)\"、操作者 Email \"([^\"]*)\" 與任何密碼")]
    public async Task Then停權通知信(string toEmail, string reason, string actorEmail)
    {
        await using var db = setup.Db();
        var messages = await db.OutboxMessages.Where(m => m.ToEmail == toEmail && m.Subject.Contains("停權")).ToListAsync();
        Assert.Single(messages);
        Assert.Contains("客服", messages[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(reason, messages[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(actorEmail, messages[0].Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, messages[0].Body, StringComparison.Ordinal);
    }

    [Then("應寄給 \"([^\"]*)\" 一封停權通知信，內文列出被斷路的應用名稱 \"([^\"]*)\" 與 \"([^\"]*)\"，且不含停權原因 \"([^\"]*)\" 與操作者 Email \"([^\"]*)\"")]
    public async Task Then停權通知信含應用(string toEmail, string app1, string app2, string reason, string actorEmail)
    {
        await using var db = setup.Db();
        var messages = await db.OutboxMessages.Where(m => m.ToEmail == toEmail && m.Subject.Contains("停權")).ToListAsync();
        Assert.Single(messages);
        Assert.Contains("客服", messages[0].Body, StringComparison.Ordinal);
        Assert.Contains(app1, messages[0].Body, StringComparison.Ordinal);
        Assert.Contains(app2, messages[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(reason, messages[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(actorEmail, messages[0].Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, messages[0].Body, StringComparison.Ordinal);
    }

    [Then("應寄給 \"([^\"]*)\" 一封復權通知信，不含操作者 Email \"([^\"]*)\" 與任何密碼")]
    public async Task Then復權通知信(string toEmail, string actorEmail)
    {
        await using var db = setup.Db();
        var messages = await db.OutboxMessages
            .Where(m => m.ToEmail == toEmail && m.Subject == MemberSuspensionHandler.ReinstatedSubject)
            .ToListAsync();
        Assert.Single(messages);
        Assert.DoesNotContain(actorEmail, messages[0].Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, messages[0].Body, StringComparison.Ordinal);
    }

    [Then("不應寄出任何停權通知信")]
    [Then("不應寄出任何停權或復權通知信")]
    public async Task Then無通知信()
    {
        await using var db = setup.Db();
        Assert.Equal(0, await db.OutboxMessages.CountAsync(m => m.Subject.Contains("停權") || m.Subject.Contains("復權")));
    }

    [Then("回應的連帶斷路應用應僅包含 \"([^\"]*)\" 與 \"([^\"]*)\"")]
    public async Task Then回應斷路應用兩個(string app1, string app2)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        var names = body.GetProperty("suspendedApplications").EnumerateArray().Select(x => x.GetProperty("name").GetString()).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { app1, app2 }.OrderBy(x => x).ToArray(), names);
    }

    [Then("回應的連帶斷路應用應為空")]
    public async Task Then回應斷路應用為空()
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        Assert.Equal(0, body.GetProperty("suspendedApplications").GetArrayLength());
    }

    [Then("回應的斷路器統計應為作廢 (\\d+) 把 API Key、(\\d+) 筆授權、(\\d+) 個 Token")]
    public async Task Then回應斷路統計(int keys, int auths, int tokens)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());
        var cb = body.GetProperty("circuitBreaker");
        Assert.Equal(keys, cb.GetProperty("revokedApiKeys").GetInt32());
        Assert.Equal(auths, cb.GetProperty("revokedAuthorizations").GetInt64());
        Assert.Equal(tokens, cb.GetProperty("revokedTokens").GetInt64());
    }

    [Then("回應的仍為停用中應用清單應包含 \"([^\"]*)\" 與 \"([^\"]*)\"")]
    public Task Then回應仍停用應用(string app1, string app2) => this.Then回應斷路應用兩個(app1, app2);

    [Then("應用專案 \"([^\"]*)\" 的狀態應為 \"([^\"]*)\"，API Key、授權與 Token 皆已作廢，且 OAuth Client 標記為停用")]
    public async Task Then應用已斷路(string appName, string status)
    {
        var (appId, clientId, _) = this._apps[appName];
        await using var devDb = this.DeveloperDb();
        var app = await devDb.Applications.AsNoTracking().SingleAsync(a => a.Id == appId);
        Assert.Equal(Enum.Parse<ApplicationStatus>(status), app.Status);
        Assert.Equal(0, await devDb.ApiKeys.CountAsync(k => k.ApplicationId == appId && k.RevokedAt == null));

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var client = await clients.FindByClientIdAsync(clientId);
        var props = await clients.GetPropertiesAsync(client!);
        Assert.True(props.TryGetValue(ClientProperties.Suspended, out var val) && val.ValueKind == JsonValueKind.True);
        var oidId = (await clients.GetIdAsync(client!, CancellationToken.None))!;
        await foreach (var auth in authorizations.FindByApplicationIdAsync(oidId))
        {
            Assert.Equal(Statuses.Revoked, await authorizations.GetStatusAsync(auth));
        }
        await foreach (var tok in tokens.FindByApplicationIdAsync(oidId))
        {
            Assert.Equal(Statuses.Revoked, await tokens.GetStatusAsync(tok));
        }
    }

    [Then("應用專案 \"([^\"]*)\" 的狀態應為 \"([^\"]*)\"，且 API Key 已作廢")]
    public async Task Then應用已停用且Key作廢(string appName, string status)
    {
        var (appId, _, _) = this._apps[appName];
        await using var devDb = this.DeveloperDb();
        var app = await devDb.Applications.AsNoTracking().SingleAsync(a => a.Id == appId);
        Assert.Equal(Enum.Parse<ApplicationStatus>(status), app.Status);
        Assert.Equal(0, await devDb.ApiKeys.CountAsync(k => k.ApplicationId == appId && k.RevokedAt == null));
    }

    [Then("應用專案 \"([^\"]*)\" 的狀態應仍為 \"([^\"]*)\"")]
    public async Task Then應用狀態仍為(string appName, string status)
    {
        var (appId, _, _) = this._apps[appName];
        await using var devDb = this.DeveloperDb();
        var app = await devDb.Applications.AsNoTracking().SingleAsync(a => a.Id == appId);
        Assert.Equal(Enum.Parse<ApplicationStatus>(status), app.Status);
    }

    [Then("應用專案 \"([^\"]*)\" 的狀態應仍為 \"([^\"]*)\" 且 API Key 仍然有效")]
    public async Task Then應用與Key仍有效(string appName, string status)
    {
        await this.Then應用狀態仍為(appName, status);
        var (appId, _, _) = this._apps[appName];
        await using var devDb = this.DeveloperDb();
        Assert.True(await devDb.ApiKeys.AnyAsync(k => k.ApplicationId == appId && k.RevokedAt == null));
    }

    [Then("應用專案 \"([^\"]*)\" 的狀態應仍為 \"([^\"]*)\"、API Key 與他人授權及 Token 仍然有效，且 OAuth Client 未被標記為停用")]
    public async Task Then應用與Client皆未動(string appName, string status)
    {
        await this.Then應用與Key仍有效(appName, status);
        var (_, clientId, _) = this._apps[appName];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var client = await clients.FindByClientIdAsync(clientId);
        var props = await clients.GetPropertiesAsync(client!);
        Assert.False(props.TryGetValue(ClientProperties.Suspended, out var val) && val.ValueKind == JsonValueKind.True);
    }

    [Then("應導回前端並帶上 \"([^\"]*)\"")]
    public void Then導回前端(string queryPart)
    {
        var status = (int)testBase.LastResponse!.StatusCode;
        Assert.InRange(status, 300, 399);
        var location = testBase.LastResponse.Headers.Location?.ToString() ?? string.Empty;
        Assert.Contains(queryPart, location, StringComparison.Ordinal);
    }

    [Then("登入應成功")]
    public void Then登入成功() => Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);

    [Then("兩個回應應為一個 (\\d+) 與一個 (\\d+)（([^）]*)）")]
    public void Then兩個回應(int firstStatus, int secondStatus, string errorType)
    {
        Assert.Equal(2, this._concurrentStatuses.Count);
        Assert.Contains(firstStatus, this._concurrentStatuses);
        Assert.Contains(secondStatus, this._concurrentStatuses);
        Assert.Contains($"https://auth.1111.com.tw/errors/{errorType}", this._concurrentErrorTypes);
    }

    [Then("稽核紀錄應僅有 (\\d+) 筆 \"([^\"]*)\" 與 (\\d+) 筆 \"([^\"]*)\"")]
    public async Task Then稽核僅各幾筆(int count1, string action1, int count2, string action2)
    {
        var logs = await setup.AuditLogsAsync();
        Assert.Equal(count1, logs.Count(l => l.Action == action1));
        Assert.Equal(count2, logs.Count(l => l.Action == action2));
    }

    [Then("應僅寄出 (\\d+) 封停權通知信給 \"([^\"]*)\"")]
    public async Task Then僅寄一封停權信(int count, string email)
    {
        await using var db = setup.Db();
        Assert.Equal(count, await db.OutboxMessages.CountAsync(m => m.ToEmail == email && m.Subject.Contains("停權")));
    }

    // ---- 內部輔助 ----

    private DeveloperApiDbContext DeveloperDb() => new(
        new DbContextOptionsBuilder<DeveloperApiDbContext>()
            .UseNpgsql(setup.ConnectionString, npgsql => npgsql.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options);

    private async Task SendSuspensionAsync(string actor, string password, string target, string reason, string? clientIp)
    {
        var targetMember = await setup.MemberAsync(target);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/suspensions")
        {
            Content = JsonContent.Create(new { memberId = targetMember.Id, currentPassword = password, reason }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        if (clientIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", clientIp);
        }

        await testBase.SendAndRecordAsync(request);
    }

    private async Task SendReinstatementAsync(string actor, string password, string target, string reason, string? clientIp)
    {
        var targetMember = await setup.MemberAsync(target);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/reinstatements")
        {
            Content = JsonContent.Create(new { memberId = targetMember.Id, currentPassword = password, reason }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        if (clientIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", clientIp);
        }

        await testBase.SendAndRecordAsync(request);
    }

    private async Task<string> TokenAsync(string email, string scope = "admin_api", string? role = null, bool withSession = true)
    {
        var member = await setup.MemberAsync(email);
        Guid? sid = null;
        if (withSession)
        {
            var now = DateTimeOffset.UtcNow;
            var session = new Session { Id = Guid.NewGuid(), MemberId = member.Id, CreatedAt = now, LastSeenAt = now };
            await using var db = setup.Db();
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sid = session.Id;
        }

        return TestJwtIssuer.Create(member.Id, scope: scope, role: role ?? member.Role, sessionId: sid?.ToString());
    }

    private async Task EnableTotpAsync(string email)
    {
        var member = await setup.MemberAsync(email);
        var protector = testBase.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        await using var db = setup.Db();
        var now = DateTimeOffset.UtcNow;
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = member.Id,
            ProtectedSecret = protector.Protect(TotpSecret),
            CreatedAt = now,
            EnabledAt = now,
        });
        await db.SaveChangesAsync();
    }

    private async Task EnableTotpAndLinkGoogleAsync(string email)
    {
        await this.EnableTotpAsync(email);
        var member = await setup.MemberAsync(email);
        await using var db = setup.Db();
        db.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            Provider = "google",
            Subject = $"google-{member.Id:N}",
            LinkedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private async Task<(string Cookie, string TrustedCookie)> LoginWithTotpAndTrustAsync(string email, string password)
    {
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(30));
        using var login = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password, returnUrl = (string?)null });
        Assert.Equal(202, (int)login.StatusCode);
        var challengeToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeToken").GetString();
        using var second = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login/two-factor",
            new { challengeToken, code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow()), trustDevice = true });
        Assert.Equal(200, (int)second.StatusCode);

        var setCookies = second.Headers.GetValues("Set-Cookie").ToList();
        var sessionCookie = setCookies.Single(v => v.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
        var trustedCookie = setCookies.FirstOrDefault(v => v.StartsWith("trusted_device=", StringComparison.Ordinal))?.Split(';')[0] ?? string.Empty;
        return (sessionCookie, trustedCookie);
    }

    private async Task TriggerGoogleLoginAsync(string email)
    {
        var member = await setup.MemberAsync(email);
        testBase.Factory.FakeIdp.User = new FakeUser($"google-{member.Id:N}", email, true, "Bob");

        using var noRedirectClient = testBase.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var startResp = await noRedirectClient.GetAsync("/api/v1/auth/external/google/login?returnUrl=https%3A%2F%2Fmember.1111.com.tw%2Fprofile");
        Assert.Equal(System.Net.HttpStatusCode.Found, startResp.StatusCode);

        var startCookies = startResp.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values.Select(v => v.Split(';')[0]))
            : string.Empty;

        var callbackUrl = testBase.Factory.FakeIdp.Authorize(startResp.Headers.Location!);
        using var callbackReq = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        if (!string.IsNullOrEmpty(startCookies))
        {
            callbackReq.Headers.Add("Cookie", startCookies);
        }

        await testBase.SendAndRecordAsync(callbackReq, noRedirectClient);
    }

    private async Task SeedThirdPartyOAuthAsync(string email)
    {
        var member = await setup.MemberAsync(email);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        this._thirdPartyClientId = $"tp-{Guid.NewGuid():N}";
        var client = await clients.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = this._thirdPartyClientId,
            DisplayName = "ThirdParty",
            ClientType = ClientTypes.Public,
            ConsentType = ConsentTypes.Explicit,
            Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.RefreshToken },
        });
        var appId = (await clients.GetIdAsync(client))!;
        var auth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = appId,
            Subject = member.Id.ToString(),
            Status = Statuses.Valid,
            Type = AuthorizationTypes.Permanent,
            Scopes = { "openid", "offline_access" },
        });
        var authId = (await authorizations.GetIdAsync(auth))!;
        this._bobRefreshToken = $"rt-{Guid.NewGuid():N}";
        await tokens.CreateAsync(new OpenIddictTokenDescriptor
        {
            ApplicationId = appId,
            AuthorizationId = authId,
            Subject = member.Id.ToString(),
            Status = Statuses.Valid,
            Type = TokenTypeHints.RefreshToken,
            Payload = this._bobRefreshToken,
            CreationDate = DateTimeOffset.UtcNow,
            ExpirationDate = DateTimeOffset.UtcNow.AddDays(14),
        });
    }

    private async Task SeedPendingTokensAsync(string email)
    {
        var member = await setup.MemberAsync(email);
        await using var db = setup.Db();
        var now = DateTimeOffset.UtcNow;
        this._bobTwoFactorChallengeToken = Guid.NewGuid().ToString("N");
        this._bobResetToken = Guid.NewGuid().ToString("N");
        this._bobEmailChangeToken = Guid.NewGuid().ToString("N");
        db.VerificationTokens.AddRange(
            new VerificationToken
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                Purpose = VerificationTokenPurpose.TwoFactorChallenge,
                TokenHash = VerificationTokenHasher.Hash(this._bobTwoFactorChallengeToken),
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(10),
            },
            new VerificationToken
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                Purpose = VerificationTokenPurpose.PasswordReset,
                TokenHash = VerificationTokenHasher.Hash(this._bobResetToken),
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(30),
            },
            new VerificationToken
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                Purpose = VerificationTokenPurpose.EmailChange,
                TokenHash = VerificationTokenHasher.Hash(this._bobEmailChangeToken),
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(30),
            });
        await db.SaveChangesAsync();
    }

    private async Task SeedAppAsync(string ownerEmail, string appName, string status, int apiKeyCount, bool withOAuthClient, int otherAuthCount, int otherTokenCount)
    {
        var owner = await setup.MemberAsync(ownerEmail);
        var now = DateTimeOffset.UtcNow;
        var appId = Guid.NewGuid();
        var clientId = $"app-{Guid.NewGuid():N}";
        var keyIds = new List<Guid>();

        await using (var devDb = this.DeveloperDb())
        {
            devDb.Applications.Add(new DeveloperApplication
            {
                Id = appId,
                OwnerMemberId = owner.Id,
                ClientId = clientId,
                Name = appName,
                Description = "test",
                ContactEmail = ownerEmail,
                Purpose = "test",
                Status = Enum.Parse<ApplicationStatus>(status),
                CreatedAt = now,
                UpdatedAt = now,
            });
            for (var i = 0; i < apiKeyCount; i++)
            {
                var keyId = Guid.NewGuid();
                keyIds.Add(keyId);
                devDb.ApiKeys.Add(new ApiKey
                {
                    Id = keyId,
                    ApplicationId = appId,
                    Name = $"key-{i}",
                    Prefix = "ak_test_",
                    KeyHash = Guid.NewGuid().ToString("N"),
                    SecretProtected = "test-secret",
                    Scopes = ["members:read"],
                    CreatedAt = now,
                });
            }
            await devDb.SaveChangesAsync();
        }

        if (withOAuthClient)
        {
            await using var scope = testBase.Factory.Services.CreateAsyncScope();
            var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

            var client = await clients.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                DisplayName = appName,
                ClientType = ClientTypes.Public,
                ConsentType = ConsentTypes.Explicit,
                Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token },
            });
            var oidId = (await clients.GetIdAsync(client))!;
            string? lastAuthId = null;
            for (var i = 0; i < otherAuthCount; i++)
            {
                var auth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
                {
                    ApplicationId = oidId,
                    Subject = Guid.NewGuid().ToString(),
                    Status = Statuses.Valid,
                    Type = AuthorizationTypes.Permanent,
                    Scopes = { "openid" },
                });
                lastAuthId = await authorizations.GetIdAsync(auth);
            }
            for (var i = 0; i < otherTokenCount; i++)
            {
                await tokens.CreateAsync(new OpenIddictTokenDescriptor
                {
                    ApplicationId = oidId,
                    AuthorizationId = lastAuthId,
                    Subject = Guid.NewGuid().ToString(),
                    Status = Statuses.Valid,
                    Type = TokenTypeHints.AccessToken,
                    CreationDate = now,
                    ExpirationDate = now.AddMinutes(15),
                });
            }
        }

        this._apps[appName] = (appId, clientId, keyIds);
    }

    private async Task WaitForAdvisoryWaitersAsync(int count)
    {
        await using var conn = new NpgsqlConnection(setup.ConnectionString);
        await conn.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = new NpgsqlCommand("select count(*) from pg_locks where locktype = 'advisory' and not granted", conn);
            var waiting = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (waiting >= count)
            {
                return;
            }

            await Task.Delay(25);
        }
    }

    private async Task ReleaseLockAndCollectAsync()
    {
        // 釋放 AdministratorSteps 持有的角色鎖
        await adminSteps.放開角色鎖();
        foreach (var task in this._concurrentTasks)
        {
            var resp = await task;
            this._concurrentStatuses.Add((int)resp.StatusCode);
            await testBase.RecordAsync(resp);
            if (testBase.LastProblemDetails?.Type is { } errType)
            {
                this._concurrentErrorTypes.Add(errType);
            }
        }
    }
}
