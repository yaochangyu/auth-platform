using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using IdentityApi.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class LoginAttemptSteps(PostgreSqlTestBase testBase)
{
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";

    // 「該會員」= 最近一次被設定或登入的會員。
    private string _currentEmail = string.Empty;
    private string? _sessionCookie;
    private JsonElement _items;

    [Given("^已存在一名狀態為 \"(Active|Pending|Suspended)\" 的會員，Email 為 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public async Task Given已存在會員(string status, string email, string password)
    {
        await MemberSeeder.SeedMemberAsync(testBase.Factory, email, Enum.Parse<MemberStatus>(status), password);
        this._currentEmail = email;
    }

    [Given("地理位置資料庫對 IP \"([^\"]*)\" 的查詢結果為國家 \"([^\"]*)\"、城市 \"([^\"]*)\"")]
    public void Given地理位置結果(string ip, string country, string city) => testBase.Factory.GeoIp.Set(ip, country, city);

    [Given("地理位置資料庫檔案不存在")]
    public void Given資料庫檔案不存在() => testBase.Factory.GeoIp.UseMissingDatabase = true;

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 登入$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 登入$")]
    public Task When登入(string email, string password, string ip) => this.LoginAsync(email, password, ip, DefaultUserAgent);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 以 User-Agent \"([^\"]*)\" 登入$")]
    public Task When以UserAgent登入(string email, string password, string ip, string userAgent) =>
        this.LoginAsync(email, password, ip, userAgent);

    [Given("該會員有一筆 (\\d+) 天前的登入紀錄")]
    public Task Given該會員有舊紀錄(int days) => this.SeedAttemptsAsync(this._currentEmail, days, 1);

    [Given("該會員有 (\\d+) 筆 (\\d+) 天前的登入紀錄")]
    public Task Given該會員有多筆舊紀錄(int count, int days) => this.SeedAttemptsAsync(this._currentEmail, days, count);

    [Given("該會員的手機號碼為 \"([^\"]*)\"")]
    public async Task Given該會員的手機號碼(string phone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._currentEmail);
        member.PhoneNumber = phone;
        member.PhoneVerifiedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    [When("^該會員以手機號碼 \"([^\"]*)\" 與密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 登入$")]
    public Task When以手機登入(string phone, string password, string ip) => this.LoginAsync(phone, password, ip, DefaultUserAgent, rememberAs: this._currentEmail);

    [Given("另一位會員 \"([^\"]*)\" 有一筆 (\\d+) 天前的登入紀錄")]
    public async Task Given另一位會員有舊紀錄(string email, int days)
    {
        await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active);
        await this.SeedAttemptsAsync(email, days, 1);
    }

    [When("該會員攜帶登入取得的 Session Cookie 查詢登入紀錄")]
    public async Task When查詢登入紀錄()
    {
        Assert.False(string.IsNullOrEmpty(this._sessionCookie), "測試前置條件：該會員應已成功登入並取得 Session Cookie");
        await this.GetHistoryAsync(request => request.Headers.Add("Cookie", this._sessionCookie));
    }

    [When("未攜帶 Session Cookie 查詢登入紀錄")]
    public Task When未登入查詢() => this.GetHistoryAsync(_ => { });

    [When("該會員改以含 \"([^\"]*)\" 範疇的 Bearer Token 查詢登入紀錄")]
    public async Task When以Bearer查詢(string scope)
    {
        var member = await this.CurrentMemberAsync();
        await this.GetHistoryAsync(request =>
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestJwtIssuer.Create(member.Id, scope)));
    }

    [When("登入紀錄清除作業的排程時間到來")]
    public async Task When清除作業排程到來()
    {
        // 測試 factory 預設不啟動清除 Worker（各 Feature 共用資料庫，別的情境推進假時鐘會讓它誤刪不屬於自己的資料）；
        // 這裡手動啟動一個，使用本情境的假時鐘：Worker 先登記等待、時鐘推進一個週期後才清除。
        var worker = new LoginAttemptPurgeWorker(
            testBase.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            testBase.TimeProvider,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LoginAttemptPurgeWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            // 背景作業可能還沒登記好等待就先被推進時鐘，所以每個週期重推一次、輪詢結果；
            // 保留的 80 天紀錄離 90 天有 10 天餘裕，推進幾個小時不影響判斷。
            for (var cycle = 0; cycle < 20 && (await this.AttemptsAsync(this._currentEmail)).Count != 1; cycle++)
            {
                testBase.TimeProvider.Advance(LoginAttemptPurgeWorker.Interval + TimeSpan.FromMinutes(1));
                await Task.Delay(100);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Then("該會員應有 (\\d+) 筆登入紀錄")]
    public async Task Then登入紀錄筆數(int count) => Assert.Equal(count, (await this.AttemptsAsync(this._currentEmail)).Count);

    [Then("最新一筆登入紀錄應為成功，登入方式為 \"([^\"]*)\"，發生時間為目前時間")]
    public async Task Then最新為成功(string method)
    {
        var attempt = await this.LatestAsync();
        Assert.True(attempt.Succeeded);
        Assert.Null(attempt.FailureReason);
        Assert.Equal(method, attempt.Method);
        Assert.InRange((attempt.OccurredAt - testBase.TimeProvider.GetUtcNow()).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
    }

    [Then("最新一筆登入紀錄應為失敗，原因為 \"([^\"]*)\"")]
    public async Task Then最新為失敗(string reason)
    {
        var attempt = await this.LatestAsync();
        Assert.False(attempt.Succeeded);
        Assert.Equal(reason, attempt.FailureReason);
    }

    [Then("最新一筆登入紀錄的 IP 應為 \"([^\"]*)\"，國家為 \"([^\"]*)\"，城市為 \"([^\"]*)\"")]
    public async Task Then最新的IP與地點(string ip, string country, string city)
    {
        var attempt = await this.LatestAsync();
        Assert.Equal(ip, attempt.IpAddress);
        Assert.Equal(country, attempt.CountryCode);
        Assert.Equal(city, attempt.City);
    }

    [Then("最新一筆登入紀錄的國家與城市應為未知")]
    public async Task Then地點未知()
    {
        var attempt = await this.LatestAsync();
        Assert.Null(attempt.CountryCode);
        Assert.Null(attempt.City);
    }

    [Then("最新一筆登入紀錄的裝置應為 \"([^\"]*)\"，作業系統為 \"([^\"]*)\"，瀏覽器為 \"([^\"]*)\"")]
    public async Task Then裝置(string device, string os, string browser)
    {
        var attempt = await this.LatestAsync();
        Assert.Equal((device, os, browser), (attempt.DeviceType, attempt.OperatingSystem, attempt.Browser));
    }

    [Then("最新一筆登入紀錄應關聯該會員唯一的 Session")]
    public async Task Then關聯Session()
    {
        var attempt = await this.LatestAsync();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var sessions = await db.Sessions.Where(session => session.MemberId == attempt.MemberId).ToListAsync();
        Assert.Equal(attempt.SessionId, Assert.Single(sessions).Id);
    }

    [Then("最新一筆登入紀錄不應關聯任何 Session")]
    public async Task Then未關聯Session() => Assert.Null((await this.LatestAsync()).SessionId);

    [Then("資料庫中不應有帳號 \"([^\"]*)\" 也不應有來源 IP 為 \"([^\"]*)\" 的登入紀錄")]
    public async Task Then無紀錄(string email, string ip)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Empty(await db.Members.Where(member => member.Email == email).ToListAsync());
        Assert.Empty(await db.LoginAttempts.Where(attempt => attempt.IpAddress == ip).ToListAsync());
    }

    [Then("回應的登入紀錄應共 (\\d+) 筆")]
    public void Then回應筆數(int count) => Assert.Equal(count, this._items.GetArrayLength());

    [Then("回應的登入紀錄結果由新到舊依序應為 \"([^\"]*)\"")]
    public void Then回應結果順序(string expected) =>
        Assert.Equal(
            expected.Split('、'),
            this._items.EnumerateArray().Select(item => item.GetProperty("succeeded").GetBoolean() ? "成功" : "失敗"));

    [Then("回應的第 (\\d+) 筆登入紀錄應為失敗，原因為 \"([^\"]*)\"，完整 IP 為 \"([^\"]*)\"，國家代碼為 \"([^\"]*)\"，城市為 \"([^\"]*)\"")]
    public void Then回應失敗項目(int index, string reason, string ip, string country, string city)
    {
        var item = this._items[index - 1];
        Assert.False(item.GetProperty("succeeded").GetBoolean());
        Assert.Equal(reason, item.GetProperty("failureReason").GetString());
        AssertLocation(item, ip, country, city);
    }

    [Then("回應的第 (\\d+) 筆登入紀錄應為成功，完整 IP 為 \"([^\"]*)\"，國家代碼為 \"([^\"]*)\"，城市為 \"([^\"]*)\"")]
    public void Then回應成功項目(int index, string ip, string country, string city)
    {
        var item = this._items[index - 1];
        Assert.True(item.GetProperty("succeeded").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("failureReason").ValueKind);
        Assert.Equal("password", item.GetProperty("method").GetString());
        AssertLocation(item, ip, country, city);
    }

    [Then("回應的登入紀錄不應包含 IP \"([^\"]*)\"")]
    public void Then回應不含IP(string ip) =>
        Assert.DoesNotContain(this._items.EnumerateArray(), item => item.GetProperty("ipAddress").GetString() == ip);

    [Then("該會員在資料庫中應只剩 (\\d+) 筆登入紀錄")]
    public Task Then資料庫剩下(int count) => this.WaitForCountAsync(this._currentEmail, count);

    [Then("另一位會員 \"([^\"]*)\" 在資料庫中應沒有登入紀錄")]
    public Task Then另一位會員沒有紀錄(string email) => this.WaitForCountAsync(email, 0);

    private static void AssertLocation(JsonElement item, string ip, string country, string city)
    {
        Assert.Equal(ip, item.GetProperty("ipAddress").GetString());
        Assert.Equal(country, item.GetProperty("countryCode").GetString());
        Assert.Equal(city, item.GetProperty("city").GetString());
    }

    private async Task LoginAsync(string email, string password, string ip, string userAgent, string? rememberAs = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password, null)),
        };
        request.Headers.Add("X-Forwarded-For", ip);
        if (userAgent.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        var response = await testBase.SendAndRecordAsync(request);
        this._currentEmail = rememberAs ?? email;
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            this._sessionCookie = cookies.First(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
        }
    }

    private async Task GetHistoryAsync(Action<HttpRequestMessage> configure)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/login-attempts");
        configure(request);
        var response = await testBase.SendAndRecordAsync(request);
        if (response.IsSuccessStatusCode)
        {
            this._items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
        }
    }

    private async Task<Member> CurrentMemberAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.AsNoTracking().SingleAsync(member => member.Email == this._currentEmail);
    }

    private async Task<List<LoginAttempt>> AttemptsAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.LoginAttempts
            .Where(attempt => db.Members.Any(member => member.Id == attempt.MemberId && member.Email == email))
            .OrderBy(attempt => attempt.OccurredAt)
            .ToListAsync();
    }

    private async Task<LoginAttempt> LatestAsync() => (await this.AttemptsAsync(this._currentEmail)).Last();

    // 直接寫入紀錄；不呼叫 MemberSeeder（它會重設密碼與 SecurityStamp，讓已取得的 Session Cookie 失效）。
    private async Task SeedAttemptsAsync(string email, int daysAgo, int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == email)).Id;
        for (var i = 0; i < count; i++)
        {
            db.LoginAttempts.Add(new LoginAttempt
            {
                Id = Guid.NewGuid(),
                MemberId = memberId,
                OccurredAt = testBase.TimeProvider.GetUtcNow() - TimeSpan.FromDays(daysAgo) - TimeSpan.FromSeconds(i),
                Succeeded = true,
                Method = "password",
                IpAddress = $"192.0.2.{i % 250 + 1}",
            });
        }

        await db.SaveChangesAsync();
    }

    // 清除作業在背景執行，輪詢到預期筆數為止（最多 5 秒），逾時才失敗。
    private async Task WaitForCountAsync(string email, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var count = -1;
        while (DateTime.UtcNow < deadline)
        {
            count = (await this.AttemptsAsync(email)).Count;
            if (count == expected)
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Equal(expected, count);
    }
}
