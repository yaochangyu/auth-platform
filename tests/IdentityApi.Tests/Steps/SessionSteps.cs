using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using IdentityApi.Contracts;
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
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class SessionSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private const string CookieName = ".AspNetCore.Cookies";

    [When("使用者以錯誤密碼呼叫登入 API")]
    public async Task When錯誤密碼登入()
    {
        testBase.LastResponse = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login",
            new IdentityApi.Contracts.LoginRequest(scenarioContext.Get<string>("email"), "Wrong-P@ssw0rd!", null));
    }

    [Given("時間經過 (\\d+) 天")]
    [When("時間經過 (\\d+) 天")]
    public void 時間經過天(int days) => testBase.TimeProvider.Advance(TimeSpan.FromDays(days));

    [Given("時間經過 (\\d+) 分鐘")]
    [When("時間經過 (\\d+) 分鐘")]
    public void 時間經過分鐘(int minutes) => testBase.TimeProvider.Advance(TimeSpan.FromMinutes(minutes));

    [Given("使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API")]
    [When("使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API")]
    public async Task 攜帶最新Cookie呼叫取得個人檔案()
    {
        var response = await this.GetProfileAsync(scenarioContext.Get<string>("sessionCookie"));

        // 模擬瀏覽器：回應若重發 Cookie，之後一律帶最新的那一份。
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            var cookie = values.FirstOrDefault(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal));
            if (cookie is not null)
            {
                scenarioContext.Set(cookie.Split(';')[0].Trim(), "sessionCookie");
            }
        }
    }

    [When("使用者攜帶「裝置 A」的 Session Cookie 呼叫登出 API")]
    public async Task 裝置A登出()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        request.Headers.Add("Cookie", scenarioContext.Get<string>("sessionCookieA"));
        testBase.LastResponse = await testBase.Client.SendAsync(request);
    }

    [Then("使用者攜帶「裝置 A」的 Session Cookie 呼叫取得個人檔案 API 應回應 200")]
    public async Task 裝置A仍可使用()
    {
        var response = await this.GetProfileAsync(scenarioContext.Get<string>("sessionCookieA"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Then("使用者攜帶「裝置 B」的 Session Cookie 呼叫取得個人檔案 API 應回應 200")]
    public async Task 裝置B仍可使用()
    {
        var response = await this.GetProfileAsync(scenarioContext.Get<string>("sessionCookieB"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Then("該會員應有 (\\d+) 筆有效 Session")]
    public async Task 有效Session數(int expected)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        var sessions = await this.MemberSessionsAsync();
        Assert.Equal(expected, sessions.Count(s => SessionPolicy.IsActive(s.CreatedAt, s.LastSeenAt, s.RevokedAt, now)));
    }

    [Then("回應標頭 Set-Cookie 的到期時間應為目前時間加 (\\d+) 天")]
    public void Cookie到期時間(int days)
    {
        Assert.NotNull(testBase.LastResponse);
        Assert.True(testBase.LastResponse!.Headers.TryGetValues("Set-Cookie", out var values));
        var header = values!.First(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal));
        var expiresText = header.Split(';').Select(part => part.Trim())
            .First(part => part.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var expires = DateTimeOffset.Parse(expiresText, CultureInfo.InvariantCulture);

        var expected = testBase.TimeProvider.GetUtcNow() + TimeSpan.FromDays(days);
        Assert.InRange((expires - expected).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    [Then("該 Session 紀錄仍存在")]
    public async Task Session紀錄仍存在() => Assert.NotEmpty(await this.MemberSessionsAsync());

    [Then("該 Session 紀錄仍存在且已記錄撤銷時間")]
    public async Task Session紀錄已記錄撤銷時間()
    {
        var session = (await this.MemberSessionsAsync()).Single();
        Assert.NotNull(session.RevokedAt);
    }

    [Given("該會員的 Session 已在伺服器端被撤銷")]
    public async Task 伺服器端撤銷Session()
    {
        var now = testBase.TimeProvider.GetUtcNow();
        await this.UpdateLatestSessionAsync(s => s.RevokedAt = now);
    }

    [Given("該 Session 的最後活動時間為 14 天又 1 分鐘前")]
    public async Task 設定最後活動時間為14天又1分鐘前()
    {
        var lastSeen = testBase.TimeProvider.GetUtcNow() - TimeSpan.FromDays(14) - TimeSpan.FromMinutes(1);
        await this.UpdateLatestSessionAsync(s => s.LastSeenAt = lastSeen);
    }

    [Given("該 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前")]
    public async Task 設定建立於30天又1分鐘前()
    {
        var now = testBase.TimeProvider.GetUtcNow();
        await this.UpdateLatestSessionAsync(s =>
        {
            s.CreatedAt = now - TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1);
            s.LastSeenAt = now - TimeSpan.FromMinutes(1);
        });
    }

    [Then("該 Session 的最後活動時間應等於登入時間")]
    public async Task 最後活動時間等於登入時間()
    {
        var session = await this.LatestSessionAsync();
        Assert.InRange((session.LastSeenAt - session.CreatedAt).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
    }

    [Then("該 Session 的最後活動時間應為目前時間")]
    public async Task 最後活動時間為目前時間()
    {
        var session = await this.LatestSessionAsync();
        Assert.InRange((session.LastSeenAt - testBase.TimeProvider.GetUtcNow()).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
    }

    [Given("一張不含 Session 識別碼、其餘（含目前安全戳記）皆有效的舊格式 Session Cookie")]
    public async Task 建立舊格式Cookie()
    {
        var email = scenarioContext.Get<string>("email");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Email == email);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, member.Id.ToString()),
            new(ClaimTypes.Email, member.Email),
            new(ClaimTypes.Name, member.DisplayName),
            new("status", member.Status.ToString()),
            new(SecurityStampClaimTypes.ClaimType, member.SecurityStamp),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        var properties = new AuthenticationProperties
        {
            IsPersistent = true,
            IssuedUtc = testBase.TimeProvider.GetUtcNow(),
            ExpiresUtc = testBase.TimeProvider.GetUtcNow() + SessionPolicy.IdleTimeout,
        };
        var options = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var value = options.TicketDataFormat.Protect(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme));
        scenarioContext.Set($"{CookieName}={value}", "legacyCookie");
    }

    [When("使用者攜帶該舊格式 Session Cookie 呼叫取得個人檔案 API")]
    public async Task 攜帶舊格式Cookie呼叫取得個人檔案() =>
        await this.GetProfileAsync(scenarioContext.Get<string>("legacyCookie"));

    [Then("該會員共有 (\\d+) 筆 Session 紀錄")]
    public async Task Session紀錄總數(int expected) => Assert.Equal(expected, (await this.MemberSessionsAsync()).Count);

    [Then("該會員共有 (\\d+) 筆 Session 紀錄且皆已記錄撤銷時間")]
    public async Task Session紀錄皆已撤銷(int expected)
    {
        var sessions = await this.MemberSessionsAsync();
        Assert.Equal(expected, sessions.Count);
        Assert.All(sessions, session => Assert.NotNull(session.RevokedAt));
    }

    [Then("「裝置 A」的 Session 應仍有效")]
    public async Task 裝置A的Session仍有效()
    {
        var id = this.SessionIdOf(scenarioContext.Get<string>("sessionCookieA"));
        var session = (await this.MemberSessionsAsync()).Single(s => s.Id == id);
        Assert.True(SessionPolicy.IsActive(session.CreatedAt, session.LastSeenAt, session.RevokedAt, testBase.TimeProvider.GetUtcNow()));
    }

    [Then("「裝置 B」的 Session 紀錄應已記錄撤銷時間")]
    public async Task 裝置B的Session已撤銷()
    {
        var id = this.SessionIdOf(scenarioContext.Get<string>("sessionCookieB"));
        var session = (await this.MemberSessionsAsync()).Single(s => s.Id == id);
        Assert.NotNull(session.RevokedAt);
    }

    [Given("另一位會員已成功登入並取得有效的 Session Cookie")]
    public async Task 另一位會員已登入()
    {
        var email = $"session-other-{Guid.NewGuid():N}@1111.com.tw";
        await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, "P@ssw0rd2026!");
        await this.LoginCookieAsync(email, "P@ssw0rd2026!");
        scenarioContext.Set(email, "otherEmail");
    }

    [Then("另一位會員應仍有 (\\d+) 筆有效 Session")]
    public async Task 另一位會員的有效Session數(int expected)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        var sessions = await this.SessionsOfAsync(scenarioContext.Get<string>("otherEmail"));
        Assert.Equal(expected, sessions.Count(s => SessionPolicy.IsActive(s.CreatedAt, s.LastSeenAt, s.RevokedAt, now)));
    }

    [Given("使用者以新密碼 \"([^\"]*)\" 重新登入並取得有效的 Session Cookie")]
    public async Task 以新密碼重新登入(string password)
    {
        var cookie = await this.LoginCookieAsync(scenarioContext.Get<string>("email"), password);
        scenarioContext.Set(cookie, "sessionCookie");
    }

    private async Task<HttpResponseMessage> GetProfileAsync(string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", cookie);
        var response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = response;
        return response;
    }

    private Task<List<IdentityApi.Entities.Session>> MemberSessionsAsync() =>
        this.SessionsOfAsync(scenarioContext.Get<string>("email"));

    private async Task<List<IdentityApi.Entities.Session>> SessionsOfAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Sessions
            .Where(s => db.Members.Any(m => m.Id == s.MemberId && m.Email == email))
            .OrderBy(s => s.CreatedAt)
            .ToListAsync();
    }

    private Guid SessionIdOf(string cookie)
    {
        var options = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(CookieName.Length + 1)..]);
        return Guid.Parse(ticket!.Principal.FindFirstValue(SessionClaimTypes.ClaimType)!);
    }

    private async Task<string> LoginCookieAsync(string email, string password)
    {
        var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").First().Split(';')[0].Trim();
    }

    private async Task<IdentityApi.Entities.Session> LatestSessionAsync() => (await this.MemberSessionsAsync()).Last();

    private async Task UpdateLatestSessionAsync(Action<IdentityApi.Entities.Session> change)
    {
        var id = (await this.LatestSessionAsync()).Id;
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        change(await db.Sessions.SingleAsync(s => s.Id == id));
        await db.SaveChangesAsync();
    }
}
