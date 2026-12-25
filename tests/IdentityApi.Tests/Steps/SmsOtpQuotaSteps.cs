using System.Net;
using System.Net.Http.Json;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class SmsOtpQuotaSteps
{
    private IdentityApiWebApplicationFactory? _factory;
    private HttpClient? _client;
    private string _phone = string.Empty;
    private HttpResponseMessage? _last;
    private readonly List<HttpStatusCode> _statuses = new();
    private IPAddress _originalIp = IPAddress.Loopback;

    private static string NewPhone() => "09" + Random.Shared.NextInt64(10_000_000, 99_999_999);

    private static int _nextIpSequence;

    // 每次取得不重複的測試來源 IP（198.18.0.0/16，64,000 次後循環），避免與其他共用資料庫的情境互相吃到每日額度。
    private static IPAddress NextIp()
    {
        var n = Interlocked.Increment(ref _nextIpSequence);
        return IPAddress.Parse($"198.18.{(n / 250) & 0xFF}.{1 + (n % 250)}");
    }

    private void EnsureFactory(int dailyLimitPerIp = 100000, int dailyLimitPerMember = 100000, int globalDailyLimit = 100000)
    {
        if (this._factory is not null)
        {
            return;
        }

        this._factory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString) { SmsDailyLimitPerIp = dailyLimitPerIp, SmsDailyLimitPerMember = dailyLimitPerMember, SmsGlobalDailyLimit = globalDailyLimit, RemoteIp = NextIp() };
        this._client = this._factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    // 使用既有的「每 IP＋路徑每分鐘 5 次」限流是以真實時間計；單手機額度情境逐則換來源 IP，才不會被它擋掉。
    private async Task SendFromFreshIpAsync(string phone, string purpose)
    {
        this._factory!.RemoteIp = NextIp();
        await this.SendAsync(phone, purpose);
    }

    private async Task SendAsync(string phone, string purpose)
    {
        this._last = await this._client!.PostAsJsonAsync("/api/v1/auth/send-sms-otp", new { phoneNumber = phone, purpose });
        this._statuses.Add(this._last.StatusCode);
    }

    [Given("^一支全新的手機號碼$")]
    public void Given新手機()
    {
        this.EnsureFactory();
        this._phone = NewPhone();
    }

    [Given("^每個來源 IP 每日額度為 (\\d+)$")]
    public void Given每IP額度(int limit) => this.EnsureFactory(limit);

    private string? _sessionCookie;

    [Given("^全站每日簡訊上限為 (\\d+)，且時間已推進到各情境資料之外$")]
    public void Given全域上限(int limit)
    {
        this.EnsureFactory(globalDailyLimit: limit);
        // 全域額度是全站計數，資料庫又由各情境共用：把假時鐘推進 30 天，視窗內就只有本情境自己發的簡訊。
        this._factory!.TimeProvider.Advance(TimeSpan.FromDays(30));
    }

    [Given("^每個會員每日簡訊額度為 (\\d+)，且有一位已登入的會員$")]
    public async Task Given會員額度(int limit)
    {
        this.EnsureFactory(dailyLimitPerMember: limit);
        var email = $"sms-quota-{Guid.NewGuid():N}@example.com";
        await MemberSeeder.SeedMemberAsync(this._factory!, email, IdentityApi.Entities.MemberStatus.Active, "P@ssw0rd2026!");
        using var login = await this._client!.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "P@ssw0rd2026!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        this._sessionCookie = login.Headers.GetValues("Set-Cookie").First(header => header.StartsWith(".AspNetCore.Cookies=")).Split(';')[0];
    }

    [When("^這位會員連續對 (\\d+) 支不同的全新手機各發送一則簡訊$")]
    public async Task When會員連續發送(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await this.SendMemberAsync();
            Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
        }
    }

    [When("^這位會員再對另一支全新手機發送簡訊$")]
    public Task When會員再發送() => this.SendMemberAsync();

    [When("^匿名使用者對全新手機發送簡訊$")]
    public Task When匿名發送() => this.SendFromFreshIpAsync(NewPhone(), "PhoneVerification");

    [When("^全站再對一支全新手機發送簡訊$")]
    public Task When全站再發送() => this.SendFromFreshIpAsync(NewPhone(), "PhoneVerification");

    [When("^全站對 (\\d+) 支全新手機各發送一則簡訊$")]
    public async Task When全站發送(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await this.SendFromFreshIpAsync(NewPhone(), "PhoneVerification");
            Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
        }
    }

    private async Task SendMemberAsync()
    {
        this._factory!.RemoteIp = NextIp();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/send-sms-otp")
        {
            Content = JsonContent.Create(new { phoneNumber = NewPhone(), purpose = "PhoneVerification" }),
        };
        request.Headers.Add("Cookie", this._sessionCookie);
        this._last = await this._client!.SendAsync(request);
    }

    [When("^該手機依序發送 \"([^\"]*)\"、\"([^\"]*)\"、\"([^\"]*)\" 用途的簡訊，每次間隔 61 秒$")]
    public async Task When依序發送(string p1, string p2, string p3)
    {
        this._statuses.Clear();
        foreach (var purpose in new[] { p1, p2, p3 })
        {
            await this.SendFromFreshIpAsync(this._phone, purpose);
            this._factory!.TimeProvider.Advance(TimeSpan.FromSeconds(61));
        }
    }

    [Then("^這 3 次簡訊發送都應成功$")]
    public void Then三次成功() => Assert.All(this._statuses, status => Assert.Equal(HttpStatusCode.OK, status));

    [When("^再過 61 秒該手機發送 \"([^\"]*)\" 用途的簡訊$")]
    public async Task When再過後發送(string purpose)
    {
        this._factory!.TimeProvider.Advance(TimeSpan.FromSeconds(61));
        await this.SendFromFreshIpAsync(this._phone, purpose);
    }

    [When("^該手機發送 \"([^\"]*)\" 用途的簡訊$")]
    public Task When該手機發送(string purpose) => this.SendFromFreshIpAsync(this._phone, purpose);

    [When("^簡訊情境時間經過 (\\d+) 秒$")]
    public void When時間經過(int seconds) => this._factory!.TimeProvider.Advance(TimeSpan.FromSeconds(seconds));

    [When("^該手機每小時發送 3 則共 3 個小時，再發送第 10 則$")]
    public async Task When發送九則再一則()
    {
        for (var hour = 0; hour < 3; hour++)
        {
            for (var i = 0; i < 3; i++)
            {
                await this.SendFromFreshIpAsync(this._phone, "PhoneVerification");
                Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
                this._factory!.TimeProvider.Advance(TimeSpan.FromSeconds(61));
            }

            this._factory!.TimeProvider.Advance(TimeSpan.FromHours(1));
        }

        await this.SendFromFreshIpAsync(this._phone, "PhoneVerification");
        Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
    }

    [Given("^該手機已用完每小時額度$")]
    public async Task Given用完額度()
    {
        for (var i = 0; i < 3; i++)
        {
            await this.SendFromFreshIpAsync(this._phone, "PhoneVerification");
            Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
            this._factory!.TimeProvider.Advance(TimeSpan.FromSeconds(61));
        }

        await this.SendFromFreshIpAsync(this._phone, "PhoneVerification");
        Assert.Equal(HttpStatusCode.TooManyRequests, this._last!.StatusCode);
    }

    [When("^另一支全新的手機號碼發送 \"([^\"]*)\" 用途的簡訊$")]
    public Task When另一支手機(string purpose) => this.SendFromFreshIpAsync(NewPhone(), purpose);

    [When("^同一個來源 IP 對 3 支不同的全新手機各發送一則簡訊$")]
    public async Task When三支手機()
    {
        for (var i = 0; i < 3; i++)
        {
            await this.SendAsync(NewPhone(), "PhoneVerification");
            Assert.Equal(HttpStatusCode.OK, this._last!.StatusCode);
        }
    }

    [When("^同一個來源 IP 再對另一支全新手機發送簡訊$")]
    public Task When第四支() => this.SendAsync(NewPhone(), "PhoneVerification");

    [When("^換另一個來源 IP 對全新手機發送簡訊$")]
    public Task When換IP()
    {
        this._originalIp = this._factory!.RemoteIp;
        this._factory.RemoteIp = NextIp();
        return this.SendAsync(NewPhone(), "PhoneVerification");
    }

    [When("^回到原來的來源 IP 並經過 (\\d+) 秒後對全新手機發送簡訊$")]
    public Task When回原IP(int seconds)
    {
        this._factory!.RemoteIp = this._originalIp;
        this._factory.TimeProvider.Advance(TimeSpan.FromSeconds(seconds));
        return this.SendAsync(NewPhone(), "PhoneVerification");
    }

    [Then("^簡訊發送回應狀態碼應為 (\\d+)$")]
    public void Then狀態碼(int expected) => Assert.Equal(expected, (int)this._last!.StatusCode);

    [Then("^Retry-After 應為 (\\d+) 秒$")]
    public void ThenRetryAfter(int expected) => Assert.Equal(expected, int.Parse(this._last!.Headers.GetValues("Retry-After").Single()));

    [Then("^Retry-After 應大於 (\\d+) 秒$")]
    public void ThenRetryAfterGreater(int minimum) => Assert.True(int.Parse(this._last!.Headers.GetValues("Retry-After").Single()) > minimum);

    [AfterScenario]
    public void Cleanup()
    {
        this._client?.Dispose();
        this._factory?.Dispose();
    }
}
