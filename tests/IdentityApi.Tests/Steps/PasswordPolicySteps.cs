extern alias admin;

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #113：密碼政策（歷史、到期、敏感操作）的情境步驟。
[Binding]
public partial class PasswordPolicySteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private const string SessionCookieName = ".AspNetCore.Cookies";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";
    private const string ReturnUrl = "https://member.1111.com.tw/profile";

    private readonly Dictionary<string, string> _cookies = [];
    private readonly List<string> _secrets = [];
    private string _email = string.Empty;
    private string _password = "Pw1!aaaaaaaa";
    private string? _sessionCookie;
    private string? _oldSessionCookie;
    private string? _changeToken;
    private string? _challengeToken;
    private string? _resetToken;
    private string _stampBefore = string.Empty;
    private DateTimeOffset _changedAt;
    private (string? Hash, DateTimeOffset? ChangedAt) _registered;
    private List<int> _raceStatuses = [];

    private static string P(string name) => $"Pw{name.TrimStart('P')}!aaaaaaaa";

    private string NewPassword() => $"Nw{this._secrets.Count + 1}!{Guid.NewGuid():N}"[..20];

    // ---- 共用 ----

    private async Task<T> DbAsync<T>(Func<IdentityApiDbContext, Task<T>> query)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>());
    }

    private Task DbAsync(Func<IdentityApiDbContext, Task> action) => this.DbAsync(async db =>
    {
        await action(db);
        return true;
    });

    private Task<Member> MemberAsync() => this.DbAsync(db => db.Members.AsNoTracking().SingleAsync(member => member.Email == this._email));

    private Task UpdateMemberAsync(Action<Member> change) => this.DbAsync(async db =>
    {
        change(await db.Members.SingleAsync(member => member.Email == this._email));
        await db.SaveChangesAsync();
    });

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, string? cookie = null, string? ip = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        var cookies = new[] { cookie }.Concat(this._cookies.Select(pair => $"{pair.Key}={pair.Value}")).Where(value => value is not null).ToList();
        if (cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies!));
        }

        if (ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", ip);
        }

        var response = await testBase.SendAndRecordAsync(request);
        if (SessionCookieOf(response) is { } issued)
        {
            this._sessionCookie = issued;
        }

        return response;
    }

    private static string? SessionCookieOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(value => value.Split(';')[0]).FirstOrDefault(pair => pair.StartsWith(SessionCookieName + "=", StringComparison.Ordinal) && pair.Length > SessionCookieName.Length + 1)
            : null;

    private async Task<JsonElement> BodyAsync() => JsonDocument.Parse(await testBase.LastResponse!.Content.ReadAsStringAsync()).RootElement;

    private Task<HttpResponseMessage> LoginAsync(string? password = null, string? ip = null)
    {
        this._secrets.Add(password ?? this._password);
        return this.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email = this._email, password = password ?? this._password, returnUrl = ReturnUrl }, ip: ip);
    }

    private async Task LoginSuccessfullyAsync()
    {
        await this.LoginAsync();
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    private async Task<HttpResponseMessage> ChangePasswordAsync(string current, string next)
    {
        this._secrets.Add(next);
        var response = await this.SendAsync(HttpMethod.Put, "/api/v1/member/password", new { currentPassword = current, newPassword = next, confirmPassword = next }, this._sessionCookie);
        if (response.IsSuccessStatusCode)
        {
            this._password = next;
        }

        return response;
    }

    private async Task<HttpResponseMessage> ResetAsync(string next)
    {
        this._secrets.Add(next);
        var response = await this.SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password", new { verificationToken = this._resetToken, newPassword = next, confirmPassword = next });
        if (response.IsSuccessStatusCode)
        {
            this._password = next;
        }

        return response;
    }

    private async Task<HttpResponseMessage> ChangeExpiredAsync(string next)
    {
        this._secrets.Add(next);
        var response = await this.SendAsync(HttpMethod.Post, "/api/v1/auth/expired-password", new { changeToken = this._changeToken, newPassword = next, confirmPassword = next });
        if (response.IsSuccessStatusCode)
        {
            this._password = next;
        }

        return response;
    }

    private async Task IssueResetTokenAsync()
    {
        this._resetToken = VerificationTokenGenerator.Generate();
        this._secrets.Add(this._resetToken);
        var member = await this.MemberAsync();
        var now = testBase.TimeProvider.GetUtcNow();
        await this.DbAsync(async db =>
        {
            db.VerificationTokens.Add(new VerificationToken
            {
                Id = Guid.NewGuid(),
                MemberId = member.Id,
                TokenHash = VerificationTokenHasher.Hash(this._resetToken),
                Purpose = VerificationTokenPurpose.PasswordReset,
                ExpiresAt = now.AddMinutes(30),
                CreatedAt = now,
            });
            await db.SaveChangesAsync();
        });
    }

    private async Task CreateMemberAsync(string email, string password)
    {
        this._email = email;
        this._password = password;
        this._secrets.Add(password);
        await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, password);
        await this.BackdateAsync(0);
    }

    private Task BackdateAsync(int days)
    {
        this._changedAt = testBase.TimeProvider.GetUtcNow().AddDays(-days);
        // 資料庫只存到微秒。
        this._changedAt = this._changedAt.AddTicks(-(this._changedAt.Ticks % 10));
        return this.UpdateMemberAsync(member => member.PasswordChangedAt = this._changedAt);
    }

    private async Task<string> ReadChangeTokenAsync()
    {
        var token = (await this.BodyAsync()).GetProperty("changeToken").GetString()!;
        this._secrets.Add(token);
        return token;
    }

    private async Task<JsonElement> StatusAsync()
    {
        await this.SendAsync(HttpMethod.Get, "/api/v1/member/password/status", cookie: this._sessionCookie);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        return await this.BodyAsync();
    }

    private Task EnableTotpAsync() => this.DbAsync(async db =>
    {
        var protector = testBase.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._email);
        var now = testBase.TimeProvider.GetUtcNow();
        db.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = member.Id, ProtectedSecret = protector.Protect(TotpSecret), EnabledAt = now, CreatedAt = now });
        await db.SaveChangesAsync();
    });

    private string TotpCode(int offsetMinutes = 0) => TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow().AddMinutes(offsetMinutes));

    private async Task<HttpResponseMessage> SecondFactorAsync(string code, bool trustDevice)
    {
        var response = await this.SendAsync(HttpMethod.Post, "/api/v1/auth/login/two-factor", new { challengeToken = this._challengeToken, code, trustDevice });
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            foreach (var pair in values.Select(value => value.Split(';')[0].Split('=', 2)).Where(pair => pair[0] != SessionCookieName && pair[1].Length > 0))
            {
                this._cookies[pair[0]] = pair[1];
            }
        }

        return response;
    }

    private async Task PassPasswordStepAsync()
    {
        await this.LoginAsync();
        Assert.Equal(202, (int)testBase.LastResponse!.StatusCode);
        this._challengeToken = (await this.BodyAsync()).GetProperty("challengeToken").GetString();
    }

    // ---- 歷史 ----

    [Given("^會員 \"([^\"]*)\" 以密碼 (P\\d) 建立並已登入$")]
    public async Task Given建立並登入(string email, string password)
    {
        await this.CreateMemberAsync(email, P(password));
        await this.LoginSuccessfullyAsync();
        this._stampBefore = (await this.MemberAsync()).SecurityStamp;
    }

    [Given("^該會員依序將密碼改為 (.+)$")]
    public async Task Given依序改密碼(string names)
    {
        foreach (var name in names.Split('、'))
        {
            await this.ChangePasswordAsync(this._password, P(name));
            Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
            testBase.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [When("^該會員將密碼由 (P\\d) 改為 (P\\d)$")]
    public Task When改密碼(string current, string next) => this.ChangePasswordAsync(P(current), P(next));

    [When("^該會員以錯誤的目前密碼將密碼改為 (P\\d)$")]
    public Task When錯誤目前密碼(string next) => this.ChangePasswordAsync("Wrong!aaaa1234", P(next));

    [Then("^該會員的密碼歷史應有 (\\d+) 筆$")]
    public async Task Then歷史筆數(int count)
    {
        var member = await this.MemberAsync();
        Assert.Equal(count, await this.DbAsync(db => db.PasswordHistories.CountAsync(entry => entry.MemberId == member.Id)));
    }

    [Then("^該會員的密碼歷史不應包含任何明文密碼$")]
    public async Task Then歷史無明文()
    {
        var member = await this.MemberAsync();
        var hashes = await this.DbAsync(db => db.PasswordHistories.Where(entry => entry.MemberId == member.Id).Select(entry => entry.PasswordHash).ToListAsync());
        Assert.All(hashes, hash => Assert.DoesNotContain(this._secrets, secret => hash.Contains(secret, StringComparison.Ordinal)));
    }

    [Then("^該會員的 Security Stamp 應未改變$")]
    public async Task Then戳記未變() => Assert.Equal(this._stampBefore, (await this.MemberAsync()).SecurityStamp);

    [Given("^該會員取得重設密碼權杖$")]
    public Task Given重設權杖() => this.IssueResetTokenAsync();

    [When("^以該權杖重設密碼為 (P\\d)$")]
    public Task When權杖重設(string name) => this.ResetAsync(P(name));

    [When("^以該權杖重設密碼為新密碼$")]
    public async Task When權杖重設新密碼() => await this.ResetAsync(this.NewPassword());

    [Given("^一名上線前就存在、目前密碼為 (P\\d) 且沒有密碼歷史的會員 \"([^\"]*)\" 已登入$")]
    public async Task Given上線前會員(string password, string email)
    {
        await this.CreateMemberAsync(email, P(password));
        await this.LoginSuccessfullyAsync();
    }

    [Given("^以 Email \"([^\"]*)\" 與密碼 (P\\d) 註冊$")]
    [When("^以 Email \"([^\"]*)\" 與密碼 (P\\d) 註冊$")]
    public async Task When註冊(string email, string password)
    {
        this._email = email;
        if (this._registered.Hash is null)
        {
            var seeded = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Pending, P(password));
            using (var scope = testBase.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                var entity = await db.Members.SingleAsync(m => m.Id == seeded.Id);
                entity.PasswordChangedAt ??= testBase.TimeProvider.GetUtcNow();
                await db.SaveChangesAsync();
            }

            var member = await this.MemberAsync();
            this._registered = (member.PasswordHash, member.PasswordChangedAt);
            testBase.TimeProvider.Advance(TimeSpan.FromMinutes(2));
            return;
        }

        await this.SendAsync(HttpMethod.Post, "/api/v1/auth/register", new { email });
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Then("^該會員的密碼雜湊與起算時間應與第一次註冊相同$")]
    public async Task Then註冊資料未變()
    {
        var member = await this.MemberAsync();
        Assert.NotNull(this._registered.ChangedAt);
        Assert.Equal(this._registered, (member.PasswordHash, member.PasswordChangedAt));
    }

    // ---- 到期 ----

    [Given("^有密碼的會員 \"([^\"]*)\"，密碼已於 (\\d+) 天前設定$")]
    public async Task Given到期會員(string email, int days)
    {
        await this.CreateMemberAsync(email, P("P1"));
        await this.BackdateAsync(days);
    }

    [Given("^該會員的密碼改為已於 (\\d+) 天前設定$")]
    public Task Given回填(int days) => this.BackdateAsync(days);

    [Given("^有密碼的會員 \"([^\"]*)\"，沒有起算時間且建立於 (\\d+) 天前$")]
    public async Task Given沒有起算時間(string email, int days)
    {
        await this.CreateMemberAsync(email, P("P1"));
        await this.UpdateMemberAsync(member =>
        {
            member.PasswordChangedAt = null;
            member.CreatedAt = testBase.TimeProvider.GetUtcNow().AddDays(-days);
        });
    }

    [When("^該會員以正確密碼登入$")]
    public async Task When正確登入() => await this.LoginAsync();

    [When("^該會員以錯誤密碼登入$")]
    public async Task When錯誤登入() => await this.LoginAsync("Wrong!aaaa1234");

    [Then("^回應的 passwordExpiresAt 應(為 null|為設定時間加 180 天)$")]
    public async Task Then到期時間(string expected)
    {
        var value = (await this.BodyAsync()).GetProperty("passwordExpiresAt");
        if (expected == "為 null")
        {
            Assert.Equal(JsonValueKind.Null, value.ValueKind);
        }
        else
        {
            Assert.Equal(this._changedAt.AddDays(180), value.GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));
        }
    }

    [Then("^回應應帶有 changeToken$")]
    public async Task Then帶票證() => Assert.False(string.IsNullOrEmpty((await this.BodyAsync()).GetProperty("changeToken").GetString()));

    [Then("^回應不應帶有 changeToken$")]
    public async Task Then不帶票證() => Assert.False((await this.BodyAsync()).TryGetProperty("changeToken", out _));

    [Then("^回應不應發給 Session Cookie$")]
    public void Then無Cookie() => Assert.Null(SessionCookieOf(testBase.LastResponse!));

    [Then("^回應應發給 Session Cookie$")]
    public void Then有Cookie() => Assert.NotNull(SessionCookieOf(testBase.LastResponse!));

    [Then("^該會員應有 1 筆原因 \"([^\"]*)\"、方式 \"([^\"]*)\" 的到期登入紀錄$")]
    public async Task Then到期登入紀錄(string reason, string method)
    {
        var member = await this.MemberAsync();
        Assert.Equal(1, await this.DbAsync(db => db.LoginAttempts.CountAsync(attempt =>
            attempt.MemberId == member.Id && !attempt.Succeeded && attempt.FailureReason == reason && attempt.Method == method)));
    }

    [Given("^該會員另有一個有效的舊 Session$")]
    public async Task Given舊Session()
    {
        var days = (testBase.TimeProvider.GetUtcNow() - this._changedAt).Days;
        await this.BackdateAsync(0);
        await this.LoginSuccessfullyAsync();
        this._oldSessionCookie = this._sessionCookie;
        await this.BackdateAsync(days);
    }

    [Given("^該會員以正確密碼登入並取得變更票證$")]
    public async Task Given取得票證()
    {
        await this.LoginAsync();
        Assert.Equal(403, (int)testBase.LastResponse!.StatusCode);
        this._changeToken = await this.ReadChangeTokenAsync();
    }

    [Given("^該會員以正確密碼登入並取得變更票證，returnUrl 為 \"/account\"$")]
    public Task Given取得票證含ReturnUrl() => this.Given取得票證();

    [When("^以變更票證設定新密碼$")]
    public async Task When票證改密碼() => await this.ChangeExpiredAsync(this.NewPassword());

    [When("^以變更票證設定與目前相同的密碼$")]
    public async Task When票證沿用目前() => await this.ChangeExpiredAsync(this._password);

    [When("^以變更票證設定第一次用過的密碼$")]
    public async Task When票證沿用最早() => await this.ChangeExpiredAsync(P("P1"));

    [Given("^該會員已依序變更過 3 次密碼$")]
    public async Task Given改三次()
    {
        await this.LoginSuccessfullyAsync();
        await this.Given依序改密碼("P2、P3、P4");
    }

    [Then("^回應的 returnUrl 應為 \"/account\"$")]
    public async Task Then回跳() => Assert.Equal(ReturnUrl, (await this.BodyAsync()).GetProperty("returnUrl").GetString());

    [Then("^舊 Session 應已失效$")]
    public async Task Then舊Session失效()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._oldSessionCookie);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(401, (int)response.StatusCode);
    }

    [Then("^該會員以新密碼登入應回應 200 且 passwordExpiresAt 為 null$")]
    public async Task Then新密碼登入()
    {
        await this.LoginSuccessfullyAsync();
        Assert.Equal(JsonValueKind.Null, (await this.BodyAsync()).GetProperty("passwordExpiresAt").ValueKind);
    }

    [When("^以同一變更票證同時送出 (\\d+) 次不同的新密碼$")]
    public async Task When並行(int count)
    {
        var tasks = Enumerable.Range(0, count).Select(async index =>
        {
            var password = $"Race{index}!aaaaaaaa";
            using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/expired-password", new { changeToken = this._changeToken, newPassword = password, confirmPassword = password });
            return (int)response.StatusCode;
        });
        this._raceStatuses = [.. await Task.WhenAll(tasks)];
    }

    [Then("^應恰好 1 次回應 200，其餘回應 401$")]
    public void Then並行結果()
    {
        Assert.Equal(1, this._raceStatuses.Count(status => status == 200));
        Assert.All(this._raceStatuses.Where(status => status != 200), status => Assert.Equal(401, status));
    }

    [Given("^該票證已成功使用過$")]
    public async Task Given票證用過()
    {
        await this.ChangeExpiredAsync(this.NewPassword());
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("^該會員再次登入取得另一張變更票證$")]
    public async Task Given另一張票證()
    {
        await this.LoginAsync();
        Assert.Equal(403, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("^該會員已用忘記密碼重設密碼$")]
    public async Task Given已重設()
    {
        await this.IssueResetTokenAsync();
        await this.ResetAsync(this.NewPassword());
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("^到期情境的會員已被停權$")]
    public Task Given停權() => this.UpdateMemberAsync(member => member.Status = MemberStatus.Suspended);

    [Given("^到期情境的會員密碼登入已停用$")]
    public Task Given停用() => LoginThrottleData.SetAsync(testBase.Factory, this._email, LoginBackoffPolicy.DisableThreshold, disabled: true);

    [Given("^該會員已登出所有裝置$")]
    public async Task Given登出全部()
    {
        // 到期中無法用密碼登入取得 Cookie：暫時回填成未到期，登入後再改回。
        var days = (testBase.TimeProvider.GetUtcNow() - this._changedAt).Days;
        await this.BackdateAsync(0);
        await this.LoginSuccessfullyAsync();
        await this.SendAsync(HttpMethod.Post, "/api/v1/member/sessions/logout-all", new { currentPassword = this._password }, this._sessionCookie);
        Assert.True(testBase.LastResponse!.IsSuccessStatusCode);
        await this.BackdateAsync(days);
    }

    [Given("^有密碼且已啟用 Authenticator 的會員 \"([^\"]*)\"，密碼已於 (\\d+) 天前設定$")]
    public async Task GivenTotp會員(string email, int days)
    {
        await this.Given到期會員(email, days);
        await this.EnableTotpAsync();
    }

    [When("^該會員提交正確的第二因子並勾選信任此裝置$")]
    public async Task When第二因子信任()
    {
        this._challengeToken = (await this.BodyAsync()).GetProperty("challengeToken").GetString();
        await this.SecondFactorAsync(this.TotpCode(), trustDevice: true);
    }

    [Given("^該會員已通過第二因子並信任此裝置$")]
    public async Task Given信任裝置()
    {
        await this.PassPasswordStepAsync();
        await this.SecondFactorAsync(this.TotpCode(), trustDevice: true);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        Assert.NotEmpty(this._cookies);
    }

    [When("^該會員在信任裝置上以正確密碼登入$")]
    public async Task When信任裝置登入() => await this.LoginAsync();

    [Then("^該會員的信任裝置應有 0 筆$")]
    public async Task Then無信任裝置()
    {
        var member = await this.MemberAsync();
        Assert.Equal(0, await this.DbAsync(db => db.TrustedDevices.CountAsync(device => device.MemberId == member.Id)));
    }

    [Given("^該會員已登入$")]
    public Task Given已登入() => this.LoginSuccessfullyAsync();

    [When("^該會員變更密碼$")]
    public async Task When變更密碼() => await this.ChangePasswordAsync(this._password, this.NewPassword());

    [Then("^該會員的密碼狀態 expiringSoon 應為 false$")]
    public async Task Then不即將到期() => Assert.False((await this.StatusAsync()).GetProperty("expiringSoon").GetBoolean());

    [When("^該會員嘗試 \"([^\"]*)\"$")]
    public async Task When敏感操作(string operation)
    {
        var (method, url, body) = operation switch
        {
            "變更 Email" => (HttpMethod.Post, "/api/v1/member/email-change", (object?)new { newEmail = "other@example.com", currentPassword = this._password }),
            "變更手機" => (HttpMethod.Put, "/api/v1/member/phone", new { phoneNumber = "0912345678", code = "123456", currentPassword = this._password }),
            "設定 Authenticator" => (HttpMethod.Post, "/api/v1/member/two-factor/totp/setup", new { currentPassword = this._password }),
            "啟用 Authenticator" => (HttpMethod.Post, "/api/v1/member/two-factor/totp/enable", new { code = "123456" }),
            "寄送 Email 驗證碼" => (HttpMethod.Post, "/api/v1/member/two-factor/email-otp/send", new { currentPassword = this._password, purpose = "enable" }),
            "啟用 Email 二階段驗證" => (HttpMethod.Post, "/api/v1/member/two-factor/email-otp/enable", new { code = "123456" }),
            "解除 Email 二階段驗證" => (HttpMethod.Post, "/api/v1/member/two-factor/email-otp/disable", new { currentPassword = this._password }),
            "重新產生復原碼" => (HttpMethod.Post, "/api/v1/member/two-factor/recovery-codes", new { currentPassword = this._password }),
            "關閉二階段驗證" => (HttpMethod.Post, "/api/v1/member/two-factor/disable", new { currentPassword = this._password }),
            "解除社群綁定" => (HttpMethod.Delete, "/api/v1/member/social-identities/google", new { currentPassword = this._password }),
            _ => throw new InvalidOperationException(operation),
        };
        await this.SendAsync(method, url, body, this._sessionCookie);
    }

    [Then("^該 Session 可以執行敏感操作$")]
    public async Task Then可敏感操作()
    {
        await this.SendAsync(HttpMethod.Post, "/api/v1/member/two-factor/totp/setup", new { currentPassword = this._password }, this._sessionCookie);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^該會員發起 Google 社群綁定$")]
    public async Task When發起綁定()
    {
        // 綁定是瀏覽器導覽，不可跟隨 302。
        using var client = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/member/social-identities/google/link?returnUrl={Uri.EscapeDataString(ReturnUrl)}");
        request.Headers.Add("Cookie", this._sessionCookie);
        await testBase.RecordAsync(await client.SendAsync(request));
    }

    [Then("^導向的網址路徑應為密碼到期頁$")]
    public void Then到期頁() =>
        Assert.EndsWith("/password-expired", testBase.LastResponse!.Headers.Location!.GetLeftPart(UriPartial.Path), StringComparison.Ordinal);

    // ---- 社群 ----

    [Given("^初始化啟用 Google 社群登入的測試伺服器$")]
    public async Task Given社群伺服器()
    {
        await testBase.StopAsync();
        await testBase.StartAsync(factory => factory.SocialProviders.Add("google"));
    }

    private async Task SocialLoginAsync()
    {
        using var client = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        testBase.Factory.FakeIdp.User = new FakeUser($"g-{this._email}", this._email, true, "社群會員");
        using var start = await client.GetAsync($"/api/v1/auth/external/google/login?returnUrl={Uri.EscapeDataString(ReturnUrl)}");
        var request = new HttpRequestMessage(HttpMethod.Get, testBase.Factory.FakeIdp.Authorize(start.Headers.Location!));
        request.Headers.Add("Cookie", string.Join("; ", start.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0])));
        var response = await client.SendAsync(request);
        await testBase.RecordAsync(response);
        this._sessionCookie = SessionCookieOf(response);
        if (response.Headers.Location is { } location && QueryHelpers.ParseQuery(location.Query).TryGetValue("challengeToken", out var token))
        {
            this._challengeToken = token;
        }
    }

    private async Task SignUpSocialAsync()
    {
        this._email = $"social-{Guid.NewGuid():N}@example.com";
        await this.SocialLoginAsync();
        Assert.NotNull(this._sessionCookie);
    }

    private async Task GivePasswordAsync(int days)
    {
        this._password = P("P1");
        var hasher = testBase.Factory.Services.CreateScope().ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        await this.UpdateMemberAsync(member => member.PasswordHash = hasher.HashPassword(member, this._password));
        await this.BackdateAsync(days);
    }

    [Given("^一名 (\\d+) 天前以社群登入建立且沒有密碼的會員已登入$")]
    public async Task Given社群會員(int days)
    {
        await this.SignUpSocialAsync();
        await this.UpdateMemberAsync(member => member.CreatedAt = testBase.TimeProvider.GetUtcNow().AddDays(-days));
    }

    [When("^查詢密碼狀態$")]
    public async Task When查詢狀態() => await this.StatusAsync();

    [Then("^密碼狀態應為沒有密碼、未到期且不需變更$")]
    public async Task Then沒有密碼()
    {
        var status = await this.BodyAsync();
        Assert.False(status.GetProperty("hasPassword").GetBoolean());
        Assert.False(status.GetProperty("expired").GetBoolean());
        Assert.False(status.GetProperty("changeRequired").GetBoolean());
    }

    private async Task<HttpResponseMessage> SetPasswordWithCodeAsync(string password)
    {
        this._secrets.Add(password);
        var response = await this.SendAsync(HttpMethod.Post, "/api/v1/member/password/set", new { code = scenarioContext.Get<string>("setCode"), newPassword = password, confirmPassword = password }, this._sessionCookie);
        if (response.IsSuccessStatusCode)
        {
            this._password = password;
        }

        return response;
    }

    private async Task SendSetCodeAsync()
    {
        await this.SendAsync(HttpMethod.Post, "/api/v1/member/password/set-code", cookie: this._sessionCookie);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
        var body = await this.DbAsync(db => db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == this._email && message.Subject == SetPasswordHandler.MailSubject)
            .OrderByDescending(message => message.CreatedAt).Select(message => message.Body).FirstAsync());
        var code = Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value;
        scenarioContext.Set(code, "setCode");
        this._secrets.Add(code);
    }

    [When("^該會員以 Email 驗證碼設定密碼$")]
    public async Task When設定密碼()
    {
        await this.SendSetCodeAsync();
        await this.SetPasswordWithCodeAsync(this.NewPassword());
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [Then("^該會員的密碼到期時間應為現在加 180 天$")]
    public async Task Then到期為180天() =>
        Assert.Equal(testBase.TimeProvider.GetUtcNow().AddDays(180), (await this.StatusAsync()).GetProperty("expiresAt").GetDateTimeOffset(), TimeSpan.FromSeconds(1));

    [Given("^有密碼且綁定社群帳號的會員，密碼已於 (\\d+) 天前設定$")]
    public async Task Given社群有密碼(int days)
    {
        await this.SignUpSocialAsync();
        await this.GivePasswordAsync(days);
    }

    [Given("^有密碼、綁定社群帳號且啟用 Authenticator 的會員，密碼已於 (\\d+) 天前設定$")]
    public async Task Given社群有密碼與Totp(int days)
    {
        await this.Given社群有密碼(days);
        await this.EnableTotpAsync();
    }

    [When("^該會員以社群帳號登入$")]
    public Task When社群登入() => this.SocialLoginAsync();

    [When("^該會員以社群帳號登入並通過第二因子$")]
    public async Task When社群登入加第二因子()
    {
        await this.SocialLoginAsync();
        await this.SecondFactorAsync(this.TotpCode(), trustDevice: false);
    }

    [Then("^應建立 Session$")]
    public void Then建立Session() => Assert.NotNull(this._sessionCookie);

    [Then("^密碼狀態應為已到期但不需變更$")]
    public async Task Then已到期不需變更()
    {
        var status = await this.StatusAsync();
        Assert.True(status.GetProperty("expired").GetBoolean());
        Assert.False(status.GetProperty("changeRequired").GetBoolean());
    }

    // ---- Bearer 與 migration ----

    [Given("^授權中心已為一名會員簽發含 profile 範疇的 Bearer Token$")]
    public async Task GivenBearer()
    {
        await this.CreateMemberAsync("exp-bearer@example.com", P("P1"));
        scenarioContext.Set(TestJwtIssuer.CreateWithSubject((await this.MemberAsync()).Id.ToString()), "bearer");
    }

    [When("^以該 Bearer Token 查詢密碼狀態$")]
    public async Task When以Bearer查詢()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/password/status");
        request.Headers.Authorization = new("Bearer", scenarioContext.Get<string>("bearer"));
        await testBase.SendAndRecordAsync(request);
    }

    [Then("^錯誤標題應含 \"([^\"]*)\"$")]
    public void Then標題(string text) => Assert.Contains(text, testBase.LastProblemDetails!.Title);

    private readonly string _migrationDatabase = $"policy_{Guid.NewGuid():N}";

    private string MigrationConnection => new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._migrationDatabase }.ConnectionString;

    private IdentityApiDbContext MigrationContext() => new(new DbContextOptionsBuilder<IdentityApiDbContext>()
        .UseNpgsql(this.MigrationConnection).UseSnakeCaseNamingConvention().Options);

    [Given("^資料庫停在本功能之前的版本，且有一名有密碼、一名密碼為空字串與一名沒有密碼的會員$")]
    public async Task Given舊版資料庫()
    {
        await FirstAdminSetupSteps.ExecuteAsync(TestRunHooks.ConnectionString, $"create database {this._migrationDatabase}");
        await using var db = this.MigrationContext();
        await db.GetService<IMigrator>().MigrateAsync("LoginBackoff");
        foreach (var (email, hash) in new (string Email, string? Hash)[] { ("has", "x"), ("empty", ""), ("none", null) })
        {
            await db.Database.ExecuteSqlAsync(
                $"insert into members (id, security_stamp, email, display_name, created_at, password_hash, status, role) values (gen_random_uuid(), 's', {email}, 'n', now() - interval '400 days', {hash}, 1, 'member')");
        }
    }

    [When("^套用本功能的資料庫 migration$")]
    public async Task When套用()
    {
        this._changedAt = DateTimeOffset.UtcNow;
        await using var db = this.MigrationContext();
        await db.Database.MigrateAsync();
    }

    [Then("^有密碼會員的 password_changed_at 應為 migration 執行時間$")]
    public async Task Then回填時間()
    {
        await using var db = this.MigrationContext();
        var value = (await db.Members.SingleAsync(member => member.Email == "has")).PasswordChangedAt;
        Assert.Equal(this._changedAt, value!.Value, TimeSpan.FromMinutes(1));
    }

    [Then("^沒有密碼與空字串會員的 password_changed_at 應為 null$")]
    public async Task Then未回填()
    {
        await using (var db = this.MigrationContext())
        {
            Assert.All(await db.Members.Where(member => member.Email != "has").ToListAsync(), member => Assert.Null(member.PasswordChangedAt));
        }

        await using (var scenario = new NpgsqlConnection(this.MigrationConnection))
        {
            NpgsqlConnection.ClearPool(scenario);
        }

        await FirstAdminSetupSteps.ExecuteAsync(TestRunHooks.ConnectionString, $"drop database {this._migrationDatabase} with (force)");
    }
}
