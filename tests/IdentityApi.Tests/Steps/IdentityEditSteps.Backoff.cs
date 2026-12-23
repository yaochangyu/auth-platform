using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 指數退避與帳號累計停用（#112）。
public partial class IdentityEditSteps
{
    private const string WrongPassword = "Wrong-P@ssw0rd!";
    private readonly List<(string Status, string Headers, string Body)> _firstSequence = [];
    private readonly List<(string Status, string Headers, string Body)> _secondSequence = [];

    // 有些 Feature 以原始 Email 種會員（不加情境後綴）：存在就用原字串，否則套用後綴。
    private async Task<string> ResolveAsync(string identifier)
    {
        if (!identifier.Contains('@'))
        {
            return this.P(identifier);
        }

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.AnyAsync(member => member.Email == identifier) ? identifier : this.A(identifier);
    }

    private async Task PostLoginAsync(string identifier, string password, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(await this.ResolveAsync(identifier), password, null)),
        };
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        await this.SendAndCaptureCookieAsync(request);
        testBase.Batch.Add(((int)testBase.LastResponse!.StatusCode, testBase.LastProblemDetails?.RetryAfterSeconds is not null));
    }

    private async Task RepeatLoginAsync(string identifier, string password, int times, Func<int, string?>? forwardedFor = null)
    {
        testBase.Batch.Clear();
        for (var i = 0; i < times; i++)
        {
            await this.PostLoginAsync(identifier, password, forwardedFor?.Invoke(i));
        }
    }

    [StepDefinition("^以 Email \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入$")]
    public Task When登入一次(string email, string password) => this.RepeatLoginAsync(email, password, 1);

    [StepDefinition("^以 Email \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入 (\\d+) 次$")]
    public Task When登入多次(string email, string password, int times) => this.RepeatLoginAsync(email, password, times);

    [StepDefinition("^以手機 \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入$")]
    public Task When手機登入(string phone, string password) => this.RepeatLoginAsync(phone, password, 1);

    [StepDefinition("^從 IP \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入 \"([^\"]*)\"$")]
    public Task When從IP登入(string ip, string password, string email) => this.RepeatLoginAsync(email, password, 1, _ => ip);

    [StepDefinition("^從 IP \"([^\"]*)\" 以錯誤密碼登入 \"([^\"]*)\" (\\d+) 次$")]
    public Task When從IP錯誤登入(string ip, string email, int times) => this.RepeatLoginAsync(email, WrongPassword, times, _ => ip);

    [StepDefinition("^\"([^\"]*)\" 已連續失敗 (\\d+) 次且等待期已過$")]
    public async Task Given已連續失敗(string email, int times)
    {
        for (var i = 1; i <= times; i++)
        {
            await this.PostLoginAsync(email, WrongPassword);
            Assert.Equal(401, (int)testBase.LastResponse!.StatusCode);
            testBase.TimeProvider.Advance(LoginBackoffPolicy.Delay(i));
        }
    }

    [StepDefinition("^回應應要求等待 (\\d+) 秒$")]
    public void Then要求等待(int seconds)
    {
        if (seconds == 0)
        {
            this.Then不要求等待();
            return;
        }

        Assert.Equal(seconds, testBase.LastProblemDetails?.RetryAfterSeconds);
        Assert.Equal(seconds.ToString(), Assert.Single(testBase.LastResponse!.Headers.GetValues("Retry-After")));
    }

    [Then("^回應不應要求等待$")]
    public void Then不要求等待()
    {
        Assert.Null(testBase.LastProblemDetails?.RetryAfterSeconds);
        Assert.False(testBase.LastResponse!.Headers.Contains("Retry-After"));
    }

    [Then("^每次回應皆不應要求等待$")]
    public void Then每次不要求等待()
    {
        Assert.NotEmpty(testBase.Batch);
        Assert.All(testBase.Batch, result => Assert.False(result.Wait));
    }

    [Then("^每次回應狀態碼皆為 (\\d+)$")]
    public void Then每次狀態碼(int status)
    {
        Assert.NotEmpty(testBase.Batch);
        Assert.All(testBase.Batch, result => Assert.Equal(status, result.Status));
    }

    [StepDefinition("^\"([^\"]*)\" 帳號累計已連續失敗 (\\d+) 次$")]
    public async Task Given帳號累計(string email, int count) =>
        await LoginThrottleData.SetAsync(testBase.Factory, await this.ResolveAsync(email), count);

    [Then("^\"([^\"]*)\" 的帳號累計失敗次數應為 (\\d+)$")]
    public async Task Then帳號累計(string email, int count) =>
        Assert.Equal(count, await LoginThrottleData.FailedCountAsync(testBase.Factory, await this.ResolveAsync(email)));

    [When("^分別以 \"([^\"]*)\" 與不存在的 \"([^\"]*)\" 執行相同的登入嘗試序列$")]
    public async Task When比較序列(string existing, string unknown, DataTable table)
    {
        await this.RunSequenceAsync(existing, table, this._firstSequence, "203.0.113.151");
        await this.RunSequenceAsync(unknown, table, this._secondSequence, "203.0.113.152");
    }

    // 兩組各自從不同 IP 送出，彼此的退避與限流不互相影響；逐筆之後各自推進時鐘。
    private async Task RunSequenceAsync(string identifier, DataTable table, List<(string, string, string)> results, string ip)
    {
        foreach (var row in table.Rows)
        {
            await this.PostLoginAsync(identifier, row["密碼"], ip);
            var response = testBase.LastResponse!;
            var headers = string.Join('\n', response.Headers.Concat(response.Content.Headers)
                .Where(header => header.Key != "Date")
                .OrderBy(header => header.Key)
                .Select(header => $"{header.Key}: {string.Join(',', header.Value)}"));
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            results.Add((((int)response.StatusCode).ToString(), headers, body.ToJsonString()));
            testBase.TimeProvider.Advance(TimeSpan.FromSeconds(int.Parse(row["之後經過秒數"])));
        }
    }

    [Then("^兩組回應的狀態碼、標頭與內容逐筆相同$")]
    public void Then兩組相同()
    {
        Assert.NotEmpty(this._firstSequence);
        Assert.Equal(this._firstSequence, this._secondSequence);
    }

    private async Task ParallelAsync(IEnumerable<HttpRequestMessage> requests)
    {
        var statuses = await Task.WhenAll(requests.Select(async request =>
        {
            using (request)
            {
                using var response = await testBase.Client.SendAsync(request);
                return (int)response.StatusCode;
            }
        }));
        this._reentryConcurrentStatuses.Clear();
        this._reentryConcurrentStatuses.AddRange(statuses);
    }

    private static HttpRequestMessage Post(string url, object body, string? ip = null, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", ip);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return request;
    }

    [When("^並行以錯誤密碼登入 \"([^\"]*)\" 10 次$")]
    public async Task When並行登入(string email)
    {
        var identifier = await this.ResolveAsync(email);
        await this.ParallelAsync(Enumerable.Range(0, 10).Select(_ => Post("/api/v1/auth/login", new LoginRequest(identifier, WrongPassword, null))).ToList());
    }

    [When("^從 10 個不同 IP 並行以錯誤密碼登入 \"([^\"]*)\"$")]
    public async Task When多IP並行登入(string email)
    {
        var identifier = await this.ResolveAsync(email);
        await this.ParallelAsync(Enumerable.Range(0, 10).Select(i => Post("/api/v1/auth/login", new LoginRequest(identifier, WrongPassword, null), $"203.0.113.{120 + i}")).ToList());
    }

    [When("^對 \"([^\"]*)\" 並行以錯誤密碼呼叫登入與 \"登出所有裝置\" 各 5 次$")]
    public async Task When跨入口並行(string email)
    {
        var identifier = await this.ResolveAsync(email);
        var cookie = this._cookieByEmail[email];
        await this.ParallelAsync(Enumerable.Range(0, 5).SelectMany(_ => new[]
        {
            Post("/api/v1/auth/login", new LoginRequest(identifier, WrongPassword, null)),
            Post("/api/v1/member/sessions/logout-all", new { currentPassword = WrongPassword }, cookie: cookie),
        }).ToList());
    }

    [When("^會員 \"([^\"]*)\" 以同一張票證從 10 個不同 IP 並行送出錯誤的驗證碼完成登入$")]
    public Task When多IP並行第二因子(string email)
    {
        var token = this._challengeByEmail[email];
        return this.ParallelAsync(Enumerable.Range(0, 10).Select(i => Post("/api/v1/auth/login/two-factor", new { challengeToken = token, code = "000000" }, $"203.0.113.{130 + i}")).ToList());
    }

    [Given("^連線來源為不受信任的位址$")]
    public void Given不受信任來源() => testBase.Factory.RemoteIp = IPAddress.Parse("198.51.100.112");

    [When("^每次帶不同的 X-Forwarded-For 以錯誤密碼登入 \"([^\"]*)\" (\\d+) 次$")]
    public Task When偽造標頭(string email, int times) => this.RepeatLoginAsync(email, WrongPassword, times, i => $"192.0.2.{i + 1}");

    [When("^再帶另一個 X-Forwarded-For 以密碼 \"([^\"]*)\" 登入 \"([^\"]*)\"$")]
    public Task When再偽造(string password, string email) => this.RepeatLoginAsync(email, password, 1, _ => "192.0.2.99");

    [When("^經代理由客戶端 IP \"([^\"]*)\" 以錯誤密碼登入 \"([^\"]*)\" (\\d+) 次，每次在最左側加不同偽造位址$")]
    public Task When代理偽造(string ip, string email, int times) => this.RepeatLoginAsync(email, WrongPassword, times, i => $"192.0.2.{i + 1}, {ip}");

    [When("^經代理由客戶端 IP \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入 \"([^\"]*)\"，最左側再加另一個偽造位址$")]
    public Task When代理再偽造(string ip, string password, string email) => this.RepeatLoginAsync(email, password, 1, _ => $"192.0.2.99, {ip}");

    [Given("^系統有一名沒有密碼的會員 \"([^\"]*)\"$")]
    public async Task Given無密碼會員(string email)
    {
        await MemberSeeder.SeedMemberAsync(testBase.Factory, this.A(email), MemberStatus.Active);
        await this.UpdateMemberAsync(this.A(email), member => member.PasswordHash = null);
    }

    [Then("^密碼雜湊驗證次數應為 (\\d+)$")]
    public void Then雜湊次數(int count) => Assert.Equal(count, testBase.Factory.PasswordVerifications);

    [When("^會員 \"([^\"]*)\" 透過忘記密碼流程將密碼重設為 \"([^\"]*)\"$")]
    public async Task When忘記密碼重設(string email, string newPassword)
    {
        var token = VerificationTokenGenerator.Generate();
        var memberId = await this.PurgeMemberIdAsync(email);
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            db.VerificationTokens.Add(new VerificationToken
            {
                Id = Guid.NewGuid(), MemberId = memberId, TokenHash = VerificationTokenHasher.Hash(token), Purpose = VerificationTokenPurpose.PasswordReset,
                ExpiresAt = testBase.TimeProvider.GetUtcNow().AddMinutes(15), CreatedAt = testBase.TimeProvider.GetUtcNow(),
            });
            await db.SaveChangesAsync();
        }

        using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(token, newPassword, newPassword));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- 清除作業 ----

    private readonly Dictionary<string, string> _throttleKeys = new();

    [Given("^有下列閒置的帳號累計紀錄$")]
    public async Task Given閒置累計(DataTable table)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = this.PurgeClock.GetUtcNow();
        foreach (var row in table.Rows)
        {
            var key = (row["類型"] == "會員" ? "m:" : "u:") + $"{row["名稱"]}-{this._suffix}";
            this._throttleKeys[row["名稱"]] = key;
            var at = now.AddDays(-int.Parse(row["閒置天數"]));
            db.LoginThrottles.Add(new LoginThrottle { AccountKey = key, FailedCount = 3, LastFailureAt = at, DisabledAt = row["停用"] == "是" ? at : null });
        }

        await db.SaveChangesAsync();
    }

    [Given("^有閒置 (\\d+) 小時的退避紀錄 \"([^\"]*)\" 與閒置 (\\d+) 小時的退避紀錄 \"([^\"]*)\"$")]
    public async Task Given閒置退避(int hours, string name, int otherHours, string otherName)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        // 清除前時鐘會推進一個週期（1 小時多一點），閒置時數以清除當下計算。
        var now = this.PurgeClock.GetUtcNow() + IdentityApi.Workers.ExpiredRecordPurgeWorker.Interval;
        foreach (var (idle, label) in new[] { (hours, name), (otherHours, otherName) })
        {
            var key = $"u:{label}-{this._suffix}";
            this._throttleKeys[label] = key;
            db.LoginBackoffs.Add(new LoginBackoff { AccountKey = key, Ip = "203.0.113.1", FailedCount = 1, LastFailureAt = now.AddHours(-idle), RetryAt = now.AddHours(-idle) });
        }

        await db.SaveChangesAsync();
    }

    [Then("^仍保留的帳號累計紀錄應為 \"([^\"]*)\"$")]
    public async Task Then保留累計(string names)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var keys = this._throttleKeys.Values.ToList();
        var remaining = await db.LoginThrottles.Where(row => keys.Contains(row.AccountKey)).Select(row => row.AccountKey).ToListAsync();
        Assert.Equal(names.Split(','), this._throttleKeys.Where(pair => remaining.Contains(pair.Value)).Select(pair => pair.Key).Order().ToArray());
    }

    [Then("^仍保留的退避紀錄應為 \"([^\"]*)\"$")]
    public async Task Then保留退避(string names)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var keys = this._throttleKeys.Values.ToList();
        var remaining = await db.LoginBackoffs.Where(row => keys.Contains(row.AccountKey)).Select(row => row.AccountKey).ToListAsync();
        Assert.Equal(names.Split(','), this._throttleKeys.Where(pair => remaining.Contains(pair.Value)).Select(pair => pair.Key).Order().ToArray());
    }
}
