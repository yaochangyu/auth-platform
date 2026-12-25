using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private TimeSpan _lastSendElapsed;
    private readonly List<SendSnapshot> _takenSnapshots = [];
    private readonly List<SendSnapshot> _unknownSnapshots = [];
    private readonly List<SendSnapshot> _takenVerifySnapshots = [];
    private readonly List<SendSnapshot> _unknownVerifySnapshots = [];

    private sealed record SendSnapshot(HttpStatusCode Status, string Body, string Headers, TimeSpan Elapsed, TimeSpan? RetryAfter);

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
    private readonly List<(HttpStatusCode Status, TimeSpan? RetryAfter, string? ErrorType)> _concurrentSendResults = [];

    [When("^以 (\\d+) 張不同補填票證同時送出混合大小寫的 Email \"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public async Task When以多張票證同時送出混合大小寫Email(int count, string emailA, string emailB)
    {
        this._concurrentSendResults.Clear();
        var subnet = Random.Shared.Next(1, 250);
        var pairs = new List<(Browser Browser, string Ticket)>(count);
        for (var i = 0; i < count; i++)
        {
            var browser = new Browser($"10.158.{subnet}.{10 + i}", this._main.UserAgent);
            this.Idp.User = new FakeUser($"g-race-{Guid.NewGuid():N}"[..18], null, false, $"並行補填{i}");
            await this.LoginAsync(browser, "google", ProfileReturnUrl);
            var ticket = QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query)["ticket"].ToString();
            pairs.Add((browser, ticket));
        }

        var results = await Task.WhenAll(pairs.Select(async (pair, i) =>
        {
            var email = i % 2 == 0 ? emailA : emailB;
            var request = new HttpRequestMessage(HttpMethod.Post, SendPath)
            {
                Content = JsonContent.Create(new { ticket = pair.Ticket, email }),
            };
            var response = await pair.Browser.SendAsync(this.Client, request);
            string? errorType = null;
            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                var body = await response.Content.ReadAsStringAsync();
                if (!string.IsNullOrWhiteSpace(body) && JsonNode.Parse(body) is JsonObject obj)
                {
                    errorType = obj["type"]?.GetValue<string>();
                }
            }
            return (response.StatusCode, response.Headers.RetryAfter?.Delta, errorType);
        }));
        this._concurrentSendResults.AddRange(results);
    }

    [Then("^該 (\\d+) 次並行補填應恰有 1 次回應 202，其餘回應 429 且 Retry-After 大於 0 秒$")]
    public void Then並行補填結果(int expectedCount)
    {
        Assert.Equal(expectedCount, this._concurrentSendResults.Count);
        Assert.Equal(1, this._concurrentSendResults.Count(r => r.Status == HttpStatusCode.Accepted));
        var limited = this._concurrentSendResults.Where(r => r.Status != HttpStatusCode.Accepted).ToList();
        Assert.Equal(expectedCount - 1, limited.Count);
        Assert.All(limited, r =>
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, r.Status);
            Assert.True(r.RetryAfter > TimeSpan.Zero && r.RetryAfter <= TimeSpan.FromSeconds(60));
            Assert.Equal("https://auth.1111.com.tw/errors/email-otp-rate-limited", r.ErrorType);
        });
    }

    [Then("^應寄出 (\\d+) 封驗證碼信到 \"([^\"]*)\"$")]
    public async Task Then寄出指定封數(int expected, string email) => Assert.Equal(expected, await this.MailCountAsync(email));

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

    [Then("^該次補填回應耗時應至少 (\\d+) 毫秒$")]
    public void Then該次補填回應耗時應至少(int minMs) =>
        Assert.True(this._lastSendElapsed.TotalMilliseconds >= minMs, $"預期至少 {minMs}ms，實際 {this._lastSendElapsed.TotalMilliseconds:F1}ms");

    [Then("^寄給 \"([^\"]*)\" 的已有帳號通知信應含登入與忘記密碼連結且不含驗證碼與帳號狀態$")]
    public async Task Then已有帳號通知信內容正確(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msg = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail.ToLower() == email.ToLower() && message.Subject == "您已有帳號")
            .SingleAsync();
        Assert.Contains("/login", msg.Body);
        Assert.Contains("/forgot-password", msg.Body);
        Assert.DoesNotMatch(@"(?<!\d)\d{6}(?!\d)", msg.Body);
        Assert.DoesNotContain("Active", msg.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Suspended", msg.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("停權", msg.Body);
        Assert.DoesNotContain("LDAP", msg.Body, StringComparison.OrdinalIgnoreCase);
    }

    [When("^分別以不同社群帳號補填已註冊的 \"([^\"]*)\" 與未註冊的 \"([^\"]*)\" 各連續送出 2 次，再於 61 秒後重送並各以錯碼驗證 6 次$")]
    public async Task When分別補填已註冊與未註冊各兩次並驗證(string takenEmail, string unknownEmail)
    {
        this._takenSnapshots.Clear();
        this._unknownSnapshots.Clear();
        this._takenVerifySnapshots.Clear();
        this._unknownVerifySnapshots.Clear();

        var subnet = Random.Shared.Next(1, 250);
        var takenBrowser = new Browser($"10.143.{subnet}.10", this._main.UserAgent);
        var unknownBrowser = new Browser($"10.143.{subnet}.20", this._main.UserAgent);

        this.Idp.User = new FakeUser("g-enum-taken", null, false, "已註冊測試");
        await this.LoginAsync(takenBrowser, "google", "https://member.1111.com.tw/profile");
        var takenTicket = QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query)["ticket"].ToString();
        for (var i = 0; i < 2; i++)
        {
            this._takenSnapshots.Add(await this.CapturePostAsync(takenBrowser, SendPath, new { ticket = takenTicket, email = takenEmail }));
        }

        this.Idp.User = new FakeUser("g-enum-unknown", null, false, "未註冊測試");
        await this.LoginAsync(unknownBrowser, "google", "https://member.1111.com.tw/profile");
        var unknownTicket = QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query)["ticket"].ToString();
        for (var i = 0; i < 2; i++)
        {
            this._unknownSnapshots.Add(await this.CapturePostAsync(unknownBrowser, SendPath, new { ticket = unknownTicket, email = unknownEmail }));
        }

        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(61));
        this._takenSnapshots.Add(await this.CapturePostAsync(takenBrowser, SendPath, new { ticket = takenTicket, email = takenEmail }));
        this._unknownSnapshots.Add(await this.CapturePostAsync(unknownBrowser, SendPath, new { ticket = unknownTicket, email = unknownEmail }));

        var realUnknownCode = await this.LatestCodeAsync(unknownEmail);
        var wrongCode = realUnknownCode == "000000" ? "111111" : "000000";
        for (var i = 0; i < 6; i++)
        {
            this._takenVerifySnapshots.Add(await this.CapturePostAsync(takenBrowser, VerifyPath, new { ticket = takenTicket, email = takenEmail, code = wrongCode }));
            this._unknownVerifySnapshots.Add(await this.CapturePostAsync(unknownBrowser, VerifyPath, new { ticket = unknownTicket, email = unknownEmail, code = wrongCode }));
        }
    }

    [Then("^兩者第一次補填回應的狀態碼（202）、內容與標頭（排除 Date）應完全相同，且各自耗時至少 (\\d+) 毫秒$")]
    public void Then第一次補填回應完全相同(int minMs)
    {
        AssertSnapshotPairEqual(this._takenSnapshots[0], this._unknownSnapshots[0], HttpStatusCode.Accepted, minMs);
    }

    [Then("^兩者第二次補填回應的狀態碼（429）、內容（排除 traceId）與標頭（含 Retry-After、排除 Date）應完全相同，且各自耗時至少 (\\d+) 毫秒$")]
    public void Then第二次補填回應完全相同(int minMs)
    {
        AssertSnapshotPairEqual(this._takenSnapshots[1], this._unknownSnapshots[1], HttpStatusCode.TooManyRequests, minMs);
        Assert.True(this._takenSnapshots[1].RetryAfter > TimeSpan.Zero);
    }

    [Then("^兩者 61 秒後重送皆應為 202，且後續 6 次錯碼驗證的狀態碼（400）、內容（排除 traceId）與標頭（排除 Date）每次皆完全相同$")]
    public void Then重送與六次錯碼驗證完全相同()
    {
        Assert.Equal(HttpStatusCode.Accepted, this._takenSnapshots[2].Status);
        Assert.Equal(HttpStatusCode.Accepted, this._unknownSnapshots[2].Status);
        for (var i = 0; i < 6; i++)
        {
            AssertSnapshotPairEqual(this._takenVerifySnapshots[i], this._unknownVerifySnapshots[i], HttpStatusCode.BadRequest, 0);
        }
    }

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
        var startedAt = Stopwatch.GetTimestamp();
        var response = await browser.SendAsync(this.Client, request);
        this._lastSendElapsed = Stopwatch.GetElapsedTime(startedAt);
        await testBase.RecordAsync(response);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.Accepted)
        {
            this._lastSentEmail = email.Trim();
        }
    }

    private async Task<SendSnapshot> CapturePostAsync(Browser browser, string path, object payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        var startedAt = Stopwatch.GetTimestamp();
        var response = await browser.SendAsync(this.Client, request);
        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var bodyText = await response.Content.ReadAsStringAsync();
        if (!string.IsNullOrWhiteSpace(bodyText) && JsonNode.Parse(bodyText) is JsonObject obj)
        {
            obj.Remove("traceId");
            bodyText = obj.ToJsonString();
        }
        var headers = string.Join("\n", response.Headers.Concat(response.Content.Headers)
            .Where(h => !string.Equals(h.Key, "Date", StringComparison.OrdinalIgnoreCase))
            .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
            .Select(h => $"{h.Key}: {string.Join(",", h.Value)}"));
        return new SendSnapshot(response.StatusCode, bodyText, headers, elapsed, response.Headers.RetryAfter?.Delta);
    }

    private static void AssertSnapshotPairEqual(SendSnapshot taken, SendSnapshot unknown, HttpStatusCode expectedStatus, int minMs)
    {
        Assert.Equal(expectedStatus, taken.Status);
        Assert.Equal(unknown.Status, taken.Status);
        Assert.Equal(unknown.Body, taken.Body);
        Assert.Equal(unknown.Headers, taken.Headers);
        if (minMs > 0)
        {
            Assert.True(taken.Elapsed.TotalMilliseconds >= minMs, $"已註冊耗時 {taken.Elapsed.TotalMilliseconds:F1}ms < {minMs}ms");
            Assert.True(unknown.Elapsed.TotalMilliseconds >= minMs, $"未註冊耗時 {unknown.Elapsed.TotalMilliseconds:F1}ms < {minMs}ms");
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
        var lowered = email.ToLowerInvariant();
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail.ToLower() == lowered && message.Subject == SocialSignupHandler.MailSubject)
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        return Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value;
    }

    private async Task<int> MailCountAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var lowered = email.ToLowerInvariant();
        return await db.OutboxMessages.CountAsync(message => message.ToEmail.ToLower() == lowered && message.Subject == SocialSignupHandler.MailSubject);
    }

    // 以同一把金鑰保護一個隨機 Id：格式合法，但資料庫沒有這張票證。
    private string ForgeTicket()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("SocialSignup.Ticket").Protect(Guid.NewGuid().ToString("N"));
    }

    private static string ExpandEmail(string email) => email.StartsWith("超長 Email", StringComparison.Ordinal) ? new string('a', 288) + "@example.com" : email;
}
