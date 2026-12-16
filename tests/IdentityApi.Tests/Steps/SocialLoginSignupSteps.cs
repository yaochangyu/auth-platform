using System.Net.Http.Json;
using System.Text.RegularExpressions;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 拿不到可用 email 時的補填流程：回呼導到補填頁帶票證，前端再走 POST /auth/external/complete 與 /complete/verify。
public partial class SocialLoginSteps
{
    private const string SendPath = "/api/v1/auth/external/complete";
    private const string VerifyPath = "/api/v1/auth/external/complete/verify";

    private string? _ticket;
    private string? _firstTicket;
    private string? _lastSentEmail;
    private string? _oldCode;

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"，沒有 email，name \"([^\"]*)\"$")]
    public void Given假提供者沒有Email(string subject, string name) => this.Idp.User = new FakeUser(subject, null, false, name);

    [Given("^假提供者的使用者為 sub \"([^\"]*)\"，沒有 email，也沒有 name$")]
    public void Given假提供者沒有Email也沒有Name(string subject) => this.Idp.User = new FakeUser(subject, null, false, null);

    [Given("^瀏覽器已以 \"([^\"]*)\" 社群登入，returnUrl 為 \"([^\"]*)\"，並在提供者端同意$")]
    public Task Given已社群登入含ReturnUrl(string provider, string returnUrl) => this.LoginAsync(this.NewBrowser(), provider, returnUrl);

    [Then("^登入頁網址應帶有 social 為 \"([^\"]*)\" 與 ticket，且 returnUrl 為 \"([^\"]*)\"$")]
    public void Then登入頁帶補填票證(string social, string returnUrl)
    {
        var location = testBase.LastResponse!.Headers.Location!;
        Assert.Equal("https://member.1111.com.tw/login", location.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(social, query["social"]);
        Assert.Equal(returnUrl, query["returnUrl"]);
        Assert.False(string.IsNullOrEmpty(query["ticket"]));
        this._ticket = query["ticket"];
    }

    [Given("^使用者已以補填票證送出 Email \"([^\"]*)\"$")]
    public async Task Given已送出Email(string email)
    {
        await this.SendCodeAsync(this.NewBrowser(), this._ticket!, email);
        Assert.Equal(202, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^使用者以補填票證送出 Email \"([^\"]*)\"$")]
    public Task When送出Email(string email) => this.SendCodeAsync(this.NewBrowser(), this._ticket!, email);

    [When("^使用者以票證 \"([^\"]*)\" 送出 Email \"([^\"]*)\"$")]
    public Task When以指定票證送出Email(string ticket, string email) => this.SendCodeAsync(this.NewBrowser(), ticket, email);

    [When("^使用者以格式合法但不存在的票證送出 Email \"([^\"]*)\"$")]
    public Task When以偽造票證送出Email(string email) => this.SendCodeAsync(this.NewBrowser(), this.ForgeTicket(), email);

    [When("^另一個瀏覽器以同一張補填票證送出 Email \"([^\"]*)\"$")]
    public Task When另一個瀏覽器送出Email(string email) => this.SendCodeAsync(this.FreshBrowser(), this._ticket!, email);

    [When("^使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 \"([^\"]*)\"$")]
    public async Task When以最近的驗證碼完成註冊(string email) => await this.VerifyAsync(this.NewBrowser(), this._ticket!, email, await this.LatestCodeAsync(this._lastSentEmail!));

    [When("^另一個瀏覽器以同一張補填票證與最近寄到的驗證碼完成註冊，Email 為 \"([^\"]*)\"$")]
    public async Task When另一個瀏覽器完成註冊(string email) => await this.VerifyAsync(this.FreshBrowser(), this._ticket!, email, await this.LatestCodeAsync(this._lastSentEmail!));

    [When("^使用者以補填票證與驗證碼 \"([^\"]*)\" 完成註冊，Email 為 \"([^\"]*)\"$")]
    public Task When以指定驗證碼完成註冊(string code, string email) => this.VerifyAsync(this.NewBrowser(), this._ticket!, email, code);

    [When("^使用者以票證 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 完成註冊，Email 為 \"([^\"]*)\"$")]
    public Task When以指定票證完成註冊(string ticket, string code, string email) => this.VerifyAsync(this.NewBrowser(), ticket, email, code);

    [When("^使用者以格式合法但不存在的票證與驗證碼 \"([^\"]*)\" 完成註冊，Email 為 \"([^\"]*)\"$")]
    public Task When以偽造票證完成註冊(string code, string email) => this.VerifyAsync(this.NewBrowser(), this.ForgeTicket(), email, code);

    [When("^使用者以補填票證連續 (\\d+) 次送出錯誤的驗證碼，Email 為 \"([^\"]*)\"$")]
    public async Task When連續送出錯誤驗證碼(int times, string email)
    {
        var real = await this.LatestCodeAsync(this._lastSentEmail!);
        var wrong = real == "000000" ? "111111" : "000000";
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.VerifyAsync(this.NewBrowser(), this._ticket!, email, wrong);
            Assert.Equal(400, (int)testBase.LastResponse!.StatusCode);
        }
    }

    [Given("^使用者已以補填票證完成註冊，Email 為 \"([^\"]*)\"$")]
    [When("^使用者已以補填票證完成註冊，Email 為 \"([^\"]*)\"$")]
    public async Task Given已完成註冊(string email) => await this.CompleteAsync(this._ticket!, email);

    [Given("^使用者已以第一張補填票證完成註冊，Email 為 \"([^\"]*)\"$")]
    public async Task Given以第一張票證完成註冊(string email)
    {
        Assert.NotNull(this._firstTicket);
        await this.CompleteAsync(this._firstTicket!, email);
    }

    [Given("^記下最近寄到 \"([^\"]*)\" 的驗證碼為舊碼$")]
    public async Task Given記下舊碼(string email) => this._oldCode = await this.LatestCodeAsync(email);

    [When("^使用者以補填票證與舊碼完成註冊，Email 為 \"([^\"]*)\"$")]
    public Task When以舊碼完成註冊(string email) => this.VerifyAsync(this.NewBrowser(), this._ticket!, email, this._oldCode!);

    private int[] _parallelStatuses = [];

    [When("^使用者以補填票證與最近寄到的驗證碼同時送出 (\\d+) 次完成註冊，Email 為 \"([^\"]*)\"$")]
    public async Task When同時完成註冊(int times, string email)
    {
        var code = await this.LatestCodeAsync(this._lastSentEmail!);
        var responses = await Task.WhenAll(Enumerable.Range(0, times).Select(_ =>
            this.NewBrowser().SendAsync(this.Client, new HttpRequestMessage(HttpMethod.Post, VerifyPath) { Content = JsonContent.Create(new { ticket = this._ticket, email, code }) })));
        this._parallelStatuses = [.. responses.Select(response => (int)response.StatusCode)];
        await testBase.RecordAsync(responses[0]);
    }

    [Then("^其中恰有 1 次回應 200，其餘回應 400 或 409$")]
    public void Then並行結果()
    {
        Assert.Equal(1, this._parallelStatuses.Count(status => status == 200));
        Assert.All(this._parallelStatuses.Where(status => status != 200), status => Assert.Contains(status, new[] { 400, 409 }));
    }

    [Then("^補填完成回應的 returnUrl 應為 \"([^\"]*)\"$")]
    public async Task Then補填完成ReturnUrl(string expected) =>
        Assert.Equal(expected, (await testBase.LastResponse!.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("returnUrl").GetString());

    [Then("^回應的 Retry-After 應大於 0 秒$")]
    public void ThenRetryAfter大於零() => Assert.True(testBase.LastResponse!.Headers.RetryAfter!.Delta!.Value > TimeSpan.Zero);

    [Then("^應寄出一封驗證碼信到 \"([^\"]*)\"$")]
    public async Task Then寄出一封(string email) => Assert.Equal(1, await this.MailCountAsync(email));

    [Then("^不應寄出任何驗證碼信到 \"([^\"]*)\"$")]
    public async Task Then沒有寄信(string email) => Assert.Equal(0, await this.MailCountAsync(email));

    private async Task CompleteAsync(string ticket, string email)
    {
        email = ExpandEmail(email);
        await this.SendCodeAsync(this.NewBrowser(), ticket, email);
        Assert.Equal(202, (int)testBase.LastResponse!.StatusCode);
        await this.VerifyAsync(this.NewBrowser(), ticket, email, await this.LatestCodeAsync(email));
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
        this._currentEmail = email;
    }

    private async Task SendCodeAsync(Browser browser, string ticket, string email)
    {
        email = ExpandEmail(email);
        var request = new HttpRequestMessage(HttpMethod.Post, SendPath) { Content = JsonContent.Create(new { ticket, email }) };
        await testBase.RecordAsync(await browser.SendAsync(this.Client, request));
        if (testBase.LastResponse!.StatusCode == System.Net.HttpStatusCode.Accepted)
        {
            this._lastSentEmail = email.Trim();
        }
    }

    private async Task VerifyAsync(Browser browser, string ticket, string email, string code)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, VerifyPath) { Content = JsonContent.Create(new { ticket, email = ExpandEmail(email), code }) };
        var response = await browser.SendAsync(this.Client, request);
        await testBase.RecordAsync(response);
        if (SessionCookieOf(response) is { } cookie)
        {
            scenarioContext.Set(cookie, "socialSessionCookie");
        }
    }

    private async Task<string> LatestCodeAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == email && message.Subject == SocialSignupHandler.MailSubject)
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        return Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value;
    }

    private async Task<int> MailCountAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.OutboxMessages.CountAsync(message => message.ToEmail == email && message.Subject == SocialSignupHandler.MailSubject);
    }

    // 以同一把金鑰保護一個隨機 Id：格式合法，但資料庫沒有這張票證。
    private string ForgeTicket()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("SocialSignup.Ticket").Protect(Guid.NewGuid().ToString("N"));
    }

    private static string ExpandEmail(string email) => email.StartsWith("超長 Email", StringComparison.Ordinal) ? new string('a', 288) + "@example.com" : email;
}
