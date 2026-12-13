using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MemberApi.Contracts;
using MemberApi.Entities;
using MemberApi.Infrastructure.Persistence;
using MemberApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace MemberApi.Tests.Steps;

[Binding]
public class DeviceSteps(PostgreSqlTestBase testBase)
{
    private static readonly Dictionary<string, string> UserAgents = new()
    {
        ["Windows Chrome"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36",
        ["iPhone Safari"] = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1",
        ["Android Chrome"] = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Mobile Safari/537.36",
    };

    private readonly Dictionary<string, (string Cookie, Guid SessionId, string Email)> _devices = [];
    private readonly Dictionary<string, string> _bearers = [];
    private string? _thirdPartyBearer;
    private string _lastEmail = string.Empty;
    private JsonElement _items;
    private string _rawBody = string.Empty;

    [Given("^會員 \"([^\"]*)\" 在「(裝置 .)」以密碼 \"([^\"]*)\" 登入，IP 為 \"([^\"]*)\"，瀏覽器為 \"([^\"]*)\"$")]
    public async Task Given裝置登入(string email, string device, string password, string ip, string browser)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password, null)),
        };
        request.Headers.Add("X-Forwarded-For", ip);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgents[browser]);
        var response = await testBase.SendAndRecordAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        var cookie = response.Headers.GetValues("Set-Cookie")
            .First(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
        var knownIds = this._devices.Values.Select(entry => entry.SessionId).ToHashSet();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        var sessions = await db.Sessions.AsNoTracking()
            .Where(session => db.Members.Any(member => member.Id == session.MemberId && member.Email == email))
            .ToListAsync();
        this._devices[device] = (cookie, sessions.Single(session => !knownIds.Contains(session.Id)).Id, email);
        this._lastEmail = email;
    }

    [Given("^該會員另有一個沒有任何登入紀錄的有效 Session「(裝置 .)」$")]
    public async Task Given沒有登入紀錄的Session(string device)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == this._lastEmail)).Id;
        var session = new Session { Id = Guid.NewGuid(), MemberId = memberId, CreatedAt = now, LastSeenAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        this._devices[device] = (string.Empty, session.Id, this._lastEmail);
    }

    [Given("^「(裝置 .)」的 Session 已被撤銷$")]
    public Task Given撤銷(string device) =>
        this.UpdateSessionAsync(device, session => session.RevokedAt = testBase.TimeProvider.GetUtcNow());

    [Given("^「(裝置 .)」的 Session 最後活動時間為 14 天又 1 分鐘前$")]
    public Task Given閒置過期(string device) =>
        this.UpdateSessionAsync(
            device, session => session.LastSeenAt = testBase.TimeProvider.GetUtcNow() - TimeSpan.FromDays(14) - TimeSpan.FromMinutes(1));

    [Given("^「(裝置 .)」的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前$")]
    public Task Given絕對期限過期(string device)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        return this.UpdateSessionAsync(device, session =>
        {
            session.CreatedAt = now - TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1);
            session.LastSeenAt = now - TimeSpan.FromMinutes(1);
        });
    }

    [When("^「(裝置 .)」登出「(裝置 .)」$")]
    public Task When登出裝置(string actor, string target) =>
        this.SendAsync(HttpMethod.Delete, $"/api/v1/member/sessions/{this._devices[target].SessionId}", this._devices[actor].Cookie);

    [Given("^「(裝置 .)」登出「(裝置 .)」$")]
    public async Task Given登出裝置(string actor, string target)
    {
        await this.When登出裝置(actor, target);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^「(裝置 .)」登出一個不存在的裝置$")]
    public Task When登出不存在的裝置(string actor) =>
        this.SendAsync(HttpMethod.Delete, $"/api/v1/member/sessions/{Guid.NewGuid()}", this._devices[actor].Cookie);

    [When("^「(裝置 .)」查詢登入中的裝置$")]
    public async Task When查詢裝置(string actor)
    {
        this._items = default;
        await this.SendAsync(HttpMethod.Get, "/api/v1/member/sessions", this._devices[actor].Cookie);
        if (testBase.LastResponse!.IsSuccessStatusCode)
        {
            this._items = JsonDocument.Parse(this._rawBody).RootElement.GetProperty("items").Clone();
        }
    }

    [When("未攜帶 Session Cookie 查詢登入中的裝置")]
    public Task When未登入查詢() => this.SendAsync(HttpMethod.Get, "/api/v1/member/sessions", null);

    [When("未攜帶 Session Cookie 登出一個不存在的裝置")]
    public Task When未登入登出() => this.SendAsync(HttpMethod.Delete, $"/api/v1/member/sessions/{Guid.NewGuid()}", null);

    [When("會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 查詢登入中的裝置")]
    public async Task When以Bearer查詢(string email, string scope) =>
        await this.SendAsync(HttpMethod.Get, "/api/v1/member/sessions", null, await this.BearerAsync(email, scope));

    [When("會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 登出一個不存在的裝置")]
    public async Task When以Bearer登出(string email, string scope) =>
        await this.SendAsync(HttpMethod.Delete, $"/api/v1/member/sessions/{Guid.NewGuid()}", null, await this.BearerAsync(email, scope));

    [Given("會員 \"([^\"]*)\" 另有一個行動端 Session「(裝置 .)」，並持有綁定該 Session 的 Bearer Token")]
    public async Task Given行動端Session(string email, string device)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == email)).Id;
        var session = new Session { Id = Guid.NewGuid(), MemberId = memberId, CreatedAt = now, LastSeenAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        this._devices[device] = (string.Empty, session.Id, email);
        this._bearers[device] = TestJwtIssuer.Create(memberId, "openid profile", sessionId: session.Id.ToString());
    }

    [Given("會員 \"([^\"]*)\" 持有不帶 sid 的第三方 Bearer Token")]
    public async Task Given第三方Bearer(string email) => this._thirdPartyBearer = await this.BearerAsync(email, "openid profile");

    [Given("^「(裝置 .)」的 Bearer Token 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    [Then("^「(裝置 .)」的 Bearer Token 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then裝置Bearer呼叫個人檔案(string device, int status) =>
        await this.AssertProfileStatusAsync(this._bearers[device], status);

    [Then("^不帶 sid 的第三方 Bearer Token 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then第三方Bearer呼叫個人檔案(int status) => await this.AssertProfileStatusAsync(this._thirdPartyBearer!, status);

    [Then("^回應中「(裝置 .)」的最後活動時間應為目前時間$")]
    public void Then最後活動時間為現在(string device) =>
        Assert.InRange(
            (this.ItemOf(device).GetProperty("lastSeenAt").GetDateTimeOffset() - testBase.TimeProvider.GetUtcNow()).Duration(),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(1));

    [Then("^「(裝置 .)」的 Session Cookie 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then裝置呼叫個人檔案(string device, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._devices[device].Cookie);
        var response = await testBase.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Then("回應的裝置清單依序應為 \"([^\"]*)\"")]
    public void Then清單依序(string expected) =>
        Assert.Equal(
            expected.Split('、'),
            this._items.EnumerateArray().Select(item => this.NameOf(item.GetProperty("sessionId").GetGuid())));

    [Then("回應內容不應包含 IP 值 \"([^\"]*)\"")]
    public void Then不含IP值(string ip) => Assert.DoesNotContain(ip, this._rawBody);

    [Then("回應的裝置清單共 (\\d+) 台")]
    public void Then清單共(int count) => Assert.Equal(count, this._items.GetArrayLength());

    [Then("回應的裝置清單不應包含 IP 欄位")]
    public void Then不含IP()
    {
        Assert.NotEmpty(this._rawBody);
        Assert.DoesNotContain("ipAddress", this._rawBody, StringComparison.OrdinalIgnoreCase);
    }

    [Then("^回應中「(裝置 .)」應為目前這台，「(裝置 .)」不是$")]
    public void Then標示目前(string current, string other)
    {
        Assert.True(this.ItemOf(current).GetProperty("isCurrent").GetBoolean());
        Assert.False(this.ItemOf(other).GetProperty("isCurrent").GetBoolean());
    }

    [Then("回應中「(裝置 .)」的地點為國家 \"([^\"]*)\"、城市 \"([^\"]*)\"，裝置為 \"([^\"]*)\"、作業系統 \"([^\"]*)\"、瀏覽器 \"([^\"]*)\"")]
    public void Then裝置資訊(string device, string country, string city, string type, string os, string browser)
    {
        var item = this.ItemOf(device);
        Assert.Equal(country, item.GetProperty("countryCode").GetString());
        Assert.Equal(city, item.GetProperty("city").GetString());
        Assert.Equal((type, os, browser), (item.GetProperty("deviceType").GetString(), item.GetProperty("operatingSystem").GetString(), item.GetProperty("browser").GetString()));
    }

    [Then("回應中「(裝置 .)」的地點為未知，裝置為 \"([^\"]*)\"、作業系統 \"([^\"]*)\"、瀏覽器 \"([^\"]*)\"")]
    public void Then未知裝置(string device, string type, string os, string browser)
    {
        var item = this.ItemOf(device);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("countryCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("city").ValueKind);
        Assert.Equal((type, os, browser), (item.GetProperty("deviceType").GetString(), item.GetProperty("operatingSystem").GetString(), item.GetProperty("browser").GetString()));
    }

    private JsonElement ItemOf(string device) =>
        this._items.EnumerateArray().Single(item => item.GetProperty("sessionId").GetGuid() == this._devices[device].SessionId);

    private string NameOf(Guid sessionId) => this._devices.Single(entry => entry.Value.SessionId == sessionId).Key;

    private async Task<string> BearerAsync(string email, string scope)
    {
        using var scopeProvider = testBase.Factory.Services.CreateScope();
        var db = scopeProvider.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == email)).Id;
        return TestJwtIssuer.Create(memberId, scope);
    }

    private async Task AssertProfileStatusAsync(string bearer, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        Assert.Equal(status, (int)(await testBase.Client.SendAsync(request)).StatusCode);
    }

    private async Task SendAsync(HttpMethod method, string url, string? cookie, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        var response = await testBase.SendAndRecordAsync(request);
        this._rawBody = await response.Content.ReadAsStringAsync();
    }

    private async Task UpdateSessionAsync(string device, Action<Session> change)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        var id = this._devices[device].SessionId;
        var session = await db.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == id);
        Assert.True(session is not null, $"找不到「{device}」的 Session");
        change(session!);
        await db.SaveChangesAsync();
    }
}
