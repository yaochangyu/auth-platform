using System.Data.Common;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 社群帳號綁定管理：以會員的 Session Cookie 呼叫 /member/social-identities，並走完「發起綁定 → 提供者 → 回呼」。
public partial class SocialLoginSteps
{
    private const string LinkPathFormat = "/api/v1/member/social-identities/{0}/link";

    [Given("^該會員以密碼 \"([^\"]*)\" 登入並記下 Session 為 \"([^\"]*)\"$")]
    public async Task Given以密碼登入(string password, string session)
    {
        var response = await this.Client.PostAsJsonAsync("/api/v1/auth/login", new { email = this._currentEmail, password });
        await testBase.RecordAsync(response);
        Assert.Equal(200, (int)response.StatusCode);
        this._sessions[session] = SessionCookieOf(response)!;
        scenarioContext.Set(this._currentEmail, "email");
    }

    [When("^以 Session \"([^\"]*)\" 查詢已綁定的社群帳號$")]
    public Task When查詢已綁定(string session) => this.SessionSendAsync(session, HttpMethod.Get, "/api/v1/member/social-identities", null);

    [Then("^已綁定清單應只有 \"([^\"]*)\"，且帶有綁定時間與最後登入時間，hasPassword 為 (true|false)$")]
    public async Task Then已綁定清單(string provider, string hasPassword)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items").EnumerateArray().ToList();
        var item = Assert.Single(items);
        Assert.Equal(provider, item.GetProperty("provider").GetString());
        Assert.True(item.TryGetProperty("linkedAt", out var linkedAt) && linkedAt.ValueKind == JsonValueKind.String);
        Assert.True(item.TryGetProperty("lastLoginAt", out var lastLogin) && lastLogin.ValueKind == JsonValueKind.String);
        Assert.Equal(bool.Parse(hasPassword), body.GetProperty("hasPassword").GetBoolean());
    }

    [When("^以 Session \"([^\"]*)\" 請求 (\\S+)$")]
    public Task When請求(string session, string path) => this.SessionSendAsync(session, HttpMethod.Get, path, null);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"，並在提供者端同意$")]
    public Task When發起綁定(string session, string provider, string returnUrl) => this.LinkAsync(session, provider, returnUrl, consent: true);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，沒有 returnUrl，並在提供者端同意$")]
    public Task When發起綁定沒有ReturnUrl(string session, string provider) => this.LinkAsync(session, provider, null, consent: true);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"，並在提供者端取消$")]
    public Task When發起綁定後取消(string session, string provider, string returnUrl) => this.LinkAsync(session, provider, returnUrl, consent: false);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"，提供者同意，但回呼時改用 Session \"([^\"]*)\"$")]
    public Task When回呼改用別人(string session, string provider, string returnUrl, string other) => this.LinkAsync(session, provider, returnUrl, consent: true, callbackSession: other);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"，提供者同意，但回呼時已沒有 Session$")]
    public Task When回呼時已登出(string session, string provider, string returnUrl) => this.LinkAsync(session, provider, returnUrl, consent: true, dropSession: true);

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，提供者同意，但回呼前該會員升為超級管理員$")]
    public async Task When回呼前升為超級管理員(string session, string provider)
    {
        var (browser, callbackUrl) = await this.PrepareLinkAsync(session, provider, "https://member.1111.com.tw/security");
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var email = scenarioContext.Get<string>("email");
            await db.Members.Where(member => member.Email == email)
                .ExecuteUpdateAsync(setters => setters.SetProperty(member => member.Role, IdentityApi.Entities.MemberRoles.SuperAdmin));
        }

        await testBase.RecordAsync(await browser.GetAsync(this.Client, callbackUrl));
    }

    [Then("^提供者使用者代號為 \"([^\"]*)\" 的社群身分應有 0 筆$")]
    public async Task Then身分零筆(string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.ExternalIdentities.IgnoreQueryFilters().AnyAsync(identity => identity.Subject == subject));
    }

    [Given("^以 Session \"([^\"]*)\" 已綁定 \"([^\"]*)\"$")]
    public async Task Given已綁定(string session, string provider)
    {
        await this.LinkAsync(session, provider, "https://member.1111.com.tw/security", consent: true);
        Assert.Contains("social=linked", testBase.LastResponse!.Headers.Location!.Query);
    }

    [When("^以 Session \"([^\"]*)\" 解除綁定 \"([^\"]*)\"，目前密碼為 \"([^\"]*)\"$")]
    public Task When解除綁定(string session, string provider, string password) => this.UnlinkAsync(session, provider, password);

    [Given("^以 Session \"([^\"]*)\" 已解除綁定 \"([^\"]*)\"，目前密碼為 \"([^\"]*)\"$")]
    public async Task Given已解除綁定(string session, string provider, string password)
    {
        await this.UnlinkAsync(session, provider, password);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^以 Session \"([^\"]*)\" 連續 (\\d+) 次以錯誤的目前密碼解除綁定 \"([^\"]*)\"$")]
    public async Task When連續錯誤解除(string session, int times, string provider)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.UnlinkAsync(session, provider, "Wrong-Passw0rd!");
        }
    }

    [Then("^該會員應只綁定 \"([^\"]*)\" 社群身分$")]
    public async Task Then只綁定(string provider)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal([provider], await db.ExternalIdentities.AsNoTracking().Where(identity => identity.MemberId == member.Id).Select(identity => identity.Provider).ToArrayAsync());
    }

    [When("^沒有登入的使用者呼叫 (\\w+) (\\S+)，內容為 (.*)$")]
    public async Task When未登入呼叫(string method, string path, string body)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (!string.IsNullOrEmpty(body))
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        await testBase.RecordAsync(await this.Client.SendAsync(request));
    }

    [When("^該會員以第三方 Bearer Token 呼叫 (\\w+) (\\S+)，內容為 (.*)$")]
    public async Task When以Bearer呼叫(string method, string path, string body)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("Authorization", "Bearer " + TestJwtIssuer.Create(member.Id, "openid profile"));
        if (!string.IsNullOrEmpty(body))
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        await testBase.RecordAsync(await this.Client.SendAsync(request));
    }

    private async Task UnlinkAsync(string session, string provider, string password) =>
        await this.SessionSendAsync(session, HttpMethod.Delete, $"/api/v1/member/social-identities/{provider}", JsonSerializer.Serialize(new { currentPassword = password }));

    private List<string> _linkResults = [];
    private (Browser Browser, Uri Callback)? _lastLink;

    // 發起綁定 → 瀏覽器到提供者授權頁 → 提供者導回回呼端點；瀏覽器帶著會員的 Session Cookie 與 OpenIddict 的關聯 Cookie。
    private async Task<(Browser Browser, Uri Callback)> PrepareLinkAsync(string session, string provider, string? returnUrl, bool consent = true)
    {
        var browser = this.FreshBrowser();
        browser.SetCookie(this._sessions[session]);
        var path = string.Format(LinkPathFormat, provider) + (returnUrl is null ? string.Empty : $"?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var start = await browser.GetAsync(this.Client, new Uri(path, UriKind.Relative));
        await testBase.RecordAsync(start);
        Assert.Equal(System.Net.HttpStatusCode.Found, start.StatusCode);
        return (browser, this.AuthorizeProvider(provider, start.Headers.Location!, consent));
    }

    private async Task LinkAsync(string session, string provider, string? returnUrl, bool consent, string? callbackSession = null, bool dropSession = false)
    {
        var (browser, callbackUrl) = await this.PrepareLinkAsync(session, provider, returnUrl, consent);
        if (callbackSession is not null)
        {
            browser.SetCookie(this._sessions[callbackSession]);
        }

        if (dropSession)
        {
            browser.RemoveCookie(SessionCookieName);
        }

        this._lastLink = (browser, callbackUrl);
        await testBase.RecordAsync(await browser.GetAsync(this.Client, callbackUrl));
    }

    [Then("^Email 為 \"([^\"]*)\" 的會員應綁定 \"([^\"]*)\" 社群身分，提供者使用者代號為 \"([^\"]*)\"$")]
    public async Task Then指定會員已綁定(string email, string provider, string subject)
    {
        var member = await this.FindMemberAsync(email);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.ExternalIdentities.AnyAsync(identity => identity.MemberId == member.Id && identity.Provider == provider && identity.Subject == subject));
    }

    [Then("^Email 為 \"([^\"]*)\" 的會員應只綁定 \"([^\"]*)\" 社群身分$")]
    public async Task Then指定會員只綁定(string email, string provider)
    {
        var member = await this.FindMemberAsync(email);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal([provider], await db.ExternalIdentities.AsNoTracking().Where(identity => identity.MemberId == member.Id).Select(identity => identity.Provider).ToArrayAsync());
    }

    [Then("^已綁定清單應為空，hasPassword 為 (true|false)$")]
    public async Task Then清單為空(string hasPassword)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("items").EnumerateArray());
        Assert.Equal(bool.Parse(hasPassword), body.GetProperty("hasPassword").GetBoolean());
    }

    [Then("^導向的網址應包含 \"([^\"]*)\"$")]
    public void Then導向網址包含(string expected) => Assert.Contains(expected, testBase.LastResponse!.Headers.Location!.ToString());

    [Given("^該會員已被停權但 Session 仍在$")]
    public async Task Given停權但Session仍在()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await db.Members.Where(member => member.Email == this._currentEmail).ExecuteUpdateAsync(setters => setters.SetProperty(member => member.Status, IdentityApi.Entities.MemberStatus.Suspended));
    }

    [Then("^提供者使用者代號為 \"([^\"]*)\" 的社群身分應只有 1 筆$")]
    public async Task Then身分只有一筆(string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await db.ExternalIdentities.IgnoreQueryFilters().CountAsync(identity => identity.Subject == subject));
    }

    [When("^會員 \"([^\"]*)\" 與 \"([^\"]*)\" 同時以同一個提供者帳號完成綁定 \"([^\"]*)\"$")]
    public async Task When兩位會員同時綁定(string first, string second, string provider)
    {
        var flows = new[]
        {
            await this.PrepareLinkAsync(first, provider, "https://member.1111.com.tw/security"),
            await this.PrepareLinkAsync(second, provider, "https://member.1111.com.tw/security"),
        };
        await this.FinishConcurrentlyAsync(flows);
    }

    [When("^會員 \"([^\"]*)\" 同時以兩個不同的 \"([^\"]*)\" 帳號完成綁定，使用者代號為 \"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public async Task When同會員同時綁兩個(string session, string provider, string firstSub, string secondSub)
    {
        var user = this.Idp.User;
        this.Idp.User = user with { Subject = firstSub, Email = $"{firstSub}@example.com" };
        var first = await this.PrepareLinkAsync(session, provider, "https://member.1111.com.tw/security");
        this.Idp.User = user with { Subject = secondSub, Email = $"{secondSub}@example.com" };
        var second = await this.PrepareLinkAsync(session, provider, "https://member.1111.com.tw/security");
        await this.FinishConcurrentlyAsync([first, second]);
    }

    private async Task FinishConcurrentlyAsync((Browser Browser, Uri Callback)[] flows)
    {
        var responses = await Task.WhenAll(flows.Select(flow => flow.Browser.GetAsync(this.Client, flow.Callback)));
        this._linkResults = [.. responses.Select(response => response.Headers.Location!.ToString())];
        await testBase.RecordAsync(responses[0]);
    }

    private readonly CommandGate _linkGate = new();
    private readonly List<string> _linkSessions = [];

    [When("^會員 \"([^\"]*)\" 綁定 \"([^\"]*)\" 的回呼停在(第一次查詢社群身分之後|寫入社群身分之前)，此時會員 \"([^\"]*)\" 以同一個提供者帳號完成綁定$")]
    public async Task When回呼暫停時另一人完成綁定(string held, string provider, string point, string other)
    {
        var heldFlow = await this.PrepareLinkAsync(held, provider, "https://member.1111.com.tw/security");
        var otherFlow = await this.PrepareLinkAsync(other, provider, "https://member.1111.com.tw/security");
        this._linkSessions.AddRange([held, other]);
        await this.FinishInterleavedAsync(heldFlow, otherFlow, beforeWrite: point == "寫入社群身分之前");
    }

    [When("^會員 \"([^\"]*)\" 重新綁定 \"([^\"]*)\" 帳號 \"([^\"]*)\" 的回呼停在寫入社群身分之前，此時改以帳號 \"([^\"]*)\" 完成綁定$")]
    public async Task When重新啟用暫停時改綁另一帳號(string session, string provider, string heldSub, string otherSub)
    {
        var user = this.Idp.User;
        this.Idp.User = user with { Subject = heldSub };
        var heldFlow = await this.PrepareLinkAsync(session, provider, "https://member.1111.com.tw/security");
        this.Idp.User = user with { Subject = otherSub, Email = $"{otherSub}@example.com" };
        var otherFlow = await this.PrepareLinkAsync(session, provider, "https://member.1111.com.tw/security");
        await this.FinishInterleavedAsync(heldFlow, otherFlow, beforeWrite: true);
    }

    // 第一個流程停在閘門，第二個流程完成後才放行。
    private async Task FinishInterleavedAsync((Browser Browser, Uri Callback) heldFlow, (Browser Browser, Uri Callback) otherFlow, bool beforeWrite)
    {
        this._linkGate.Arm(beforeWrite);

        var heldResponse = heldFlow.Browser.GetAsync(this.Client, heldFlow.Callback);
        await Task.WhenAny(this._linkGate.Held, heldResponse).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(this._linkGate.Held.IsCompleted, "回呼沒有執行到暫停點，交錯沒有發生");

        var otherResponse = otherFlow.Browser.GetAsync(this.Client, otherFlow.Callback);
        // 若修法以鎖序列化兩個請求，另一邊要等暫停者放行才會完成，所以不能無限期等它。
        await Task.WhenAny(otherResponse, Task.Delay(TimeSpan.FromSeconds(5)));
        this._linkGate.Release();

        var responses = await Task.WhenAll(heldResponse, otherResponse);
        Assert.All(responses, response => Assert.Equal(System.Net.HttpStatusCode.Found, response.StatusCode));
        this._linkResults = [.. responses.Select(response => response.Headers.Location!.ToString())];
        await testBase.RecordAsync(responses[0]);
    }

    [Then("^提供者使用者代號為 \"([^\"]*)\" 的社群身分應屬於回報綁定成功的會員$")]
    public async Task Then身分屬於成功者(string subject)
    {
        var winner = this._linkSessions[this._linkResults.FindIndex(url => url.Contains("social=linked", StringComparison.Ordinal))];
        var response = await this.SessionGetIdentitiesAsync(winner);
        Assert.Single(response.GetProperty("items").EnumerateArray());
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await db.ExternalIdentities.IgnoreQueryFilters().CountAsync(identity => identity.Subject == subject));
    }

    [Then("^提供者使用者代號為 \"([^\"]*)\" 的社群身分應仍為已解除$")]
    public async Task Then身分仍為已解除(string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var identity = await db.ExternalIdentities.IgnoreQueryFilters().AsNoTracking().SingleAsync(candidate => candidate.Subject == subject);
        Assert.NotNull(identity.UnlinkedAt);
    }

    [Then("^提供者使用者代號為 \"([^\"]*)\" 的社群身分綁定時間應為目前時間，且沒有最後登入時間$")]
    public async Task Then綁定時間已更新(string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var identity = await db.ExternalIdentities.AsNoTracking().SingleAsync(candidate => candidate.Subject == subject);
        // PostgreSQL 只存到微秒。
        Assert.Equal(testBase.TimeProvider.GetUtcNow(), identity.LinkedAt, TimeSpan.FromMilliseconds(1));
        Assert.Null(identity.LastLoginAt);
    }

    private async Task<JsonElement> SessionGetIdentitiesAsync(string session)
    {
        await this.SessionSendAsync(session, HttpMethod.Get, "/api/v1/member/social-identities", null);
        return await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
    }

    // 一次性閘門：Arm 之後第一個符合的 external_identities 指令會停住，直到 Release；其他指令照常通過。
    private sealed class CommandGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        private bool _beforeWrite;

        public Task Held => this._held.Task;

        public void Arm(bool beforeWrite)
        {
            this._beforeWrite = beforeWrite;
            this._armed = 1;
        }

        public void Release() => this._release.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await this.HoldAsync(command, write: true);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await this.HoldAsync(command, write: true);
            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            await this.HoldAsync(command, write: false);
            return result;
        }

        private async Task HoldAsync(DbCommand command, bool write)
        {
            var sql = command.CommandText;
            var isWrite = sql.Contains("UPDATE external_identities", StringComparison.Ordinal) || sql.Contains("INSERT INTO external_identities", StringComparison.Ordinal);
            if (write != this._beforeWrite || isWrite != this._beforeWrite || !sql.Contains("external_identities", StringComparison.Ordinal)
                || Interlocked.CompareExchange(ref this._armed, 0, 1) != 1)
            {
                return;
            }

            this._held.SetResult();
            await this._release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
    }

    [Then("^恰有 1 個綁定成功，其餘為 already-linked$")]
    public void Then並行綁定結果()
    {
        Assert.Equal(1, this._linkResults.Count(url => url.Contains("social=linked", StringComparison.Ordinal)));
        Assert.All(this._linkResults.Where(url => !url.Contains("social=linked", StringComparison.Ordinal)), url => Assert.Contains("code=already-linked", url));
    }

    [When("^以 Session \"([^\"]*)\" 發起綁定 \"([^\"]*)\"，returnUrl 為 \"([^\"]*)\"，但回呼由沒有發起過的瀏覽器（Session \"([^\"]*)\"）打開$")]
    public async Task When回呼由別的瀏覽器打開(string session, string provider, string returnUrl, string victim)
    {
        var (_, callbackUrl) = await this.PrepareLinkAsync(session, provider, returnUrl);
        var other = this.FreshBrowser();
        other.SetCookie(this._sessions[victim]);
        await testBase.RecordAsync(await other.GetAsync(this.Client, callbackUrl));
    }

    [When("^重放剛才的綁定回呼$")]
    public async Task When重放綁定回呼() =>
        await testBase.RecordAsync(await this._lastLink!.Value.Browser.GetAsync(this.Client, this._lastLink.Value.Callback));
}
