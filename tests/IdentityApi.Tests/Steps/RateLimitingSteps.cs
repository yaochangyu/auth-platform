using System.Net;
using System.Net.Http.Json;
using IdentityApi.Contracts;
using IdentityApi.Tests.Support;
using Reqnroll;
using Xunit;

namespace IdentityApi.Tests.Steps;

[Binding]
public class RateLimitingSteps(PostgreSqlTestBase testBase)
{
    private const string UntrustedSourceIp = "198.51.100.200";
    private string _currentIp = "127.0.0.1";
    private readonly List<HttpResponseMessage> _previousResponses = [];

    [Given("來自客戶端 IP \"([^\"]*)\"")]
    public void Given來自客戶端Ip(string ip)
    {
        this._currentIp = ip;
        this._previousResponses.Clear();
    }

    [When("該客戶端快速連續呼叫註冊 API (\\d+) 次")]
    public async Task When該客戶端快速連續呼叫註冊Api次(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var request = CreateRegisterRequest(this._currentIp, $"ratelimit-{i}");
            var response = await testBase.SendAndRecordAsync(request);
            this._previousResponses.Add(response);
        }
    }

    [When("該客戶端快速連續呼叫忘記密碼 API (\\d+) 次")]
    public async Task When該客戶端快速連續呼叫忘記密碼Api次(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var request = CreateForgotPasswordRequest(this._currentIp, $"forgot-{i}");
            var response = await testBase.SendAndRecordAsync(request);
            this._previousResponses.Add(response);
        }
    }

    [Given("連線來源不是受信任的反向代理")]
    public void Given連線來源不受信任() => testBase.Factory.RemoteIp = IPAddress.Parse(UntrustedSourceIp);

    [When("該客戶端固定以 X-Forwarded-For \"([^\"]*)\" 快速連續呼叫註冊 API (\\d+) 次")]
    public async Task When固定XForwardedFor呼叫(string forwardedFor, int count)
    {
        for (var i = 0; i < count; i++)
        {
            this._previousResponses.Add(await testBase.SendAndRecordAsync(CreateRequest("註冊", forwardedFor, $"fixed-{i}")));
        }

        Assert.All(this._previousResponses, response => Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode));
    }

    [When("連線來源改為受信任的反向代理並轉送客戶端 IP \"([^\"]*)\" 呼叫註冊 API")]
    public Task When改由受信任代理呼叫(string clientIp)
    {
        testBase.Factory.RemoteIp = IPAddress.Parse(IdentityApiWebApplicationFactory.TrustedProxyIp);
        return testBase.SendAndRecordAsync(CreateRequest("註冊", clientIp, "victim"));
    }

    [When("該客戶端每次以不同的 X-Forwarded-For 快速連續呼叫(註冊|登入) API (\\d+) 次")]
    public async Task When每次不同XForwardedFor呼叫(string api, int count)
    {
        for (var i = 0; i < count; i++)
        {
            this._previousResponses.Add(await testBase.SendAndRecordAsync(CreateRequest(api, $"10.1.0.{i + 1}", $"spoof-{i}")));
        }
    }

    [When("^該客戶端再以另一個 X-Forwarded-For 呼叫(註冊|登入) API$")]
    public Task When再以另一個XForwardedFor呼叫(string api) =>
        testBase.SendAndRecordAsync(CreateRequest(api, "10.1.9.9", "spoof-next"));

    [When("該客戶端每次在 X-Forwarded-For 前面加上不同的偽造位址快速連續呼叫(註冊|登入) API (\\d+) 次")]
    public async Task When每次前綴偽造呼叫(string api, int count)
    {
        for (var i = 0; i < count; i++)
        {
            this._previousResponses.Add(await testBase.SendAndRecordAsync(CreateRequest(api, $"10.2.0.{i + 1}, {this._currentIp}", $"prefix-{i}")));
        }
    }

    [When("^該客戶端再於 X-Forwarded-For 前面加上另一個偽造位址呼叫(註冊|登入) API$")]
    public Task When再以前綴偽造呼叫(string api) =>
        testBase.SendAndRecordAsync(CreateRequest(api, $"10.2.9.9, {this._currentIp}", "prefix-next"));

    [Then("所有前置請求皆應獲得非 429 的回應")]
    public void Then所有前置請求皆應獲得非429的回應()
    {
        Assert.NotEmpty(this._previousResponses);
        foreach (var response in this._previousResponses)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [When("該客戶端再次呼叫註冊 API")]
    public async Task When該客戶端再次呼叫註冊Api()
    {
        var request = CreateRegisterRequest(this._currentIp, "ratelimit-next");
        await testBase.SendAndRecordAsync(request);
    }

    [When("該客戶端再次呼叫忘記密碼 API")]
    public async Task When該客戶端再次呼叫忘記密碼Api()
    {
        var request = CreateForgotPasswordRequest(this._currentIp, "forgot-next");
        await testBase.SendAndRecordAsync(request);
    }

    [When("另一來自客戶端 IP \"([^\"]*)\" 呼叫註冊 API")]
    public async Task When另一來自客戶端Ip呼叫註冊Api(string ip)
    {
        var request = CreateRegisterRequest(ip, "other-ip");
        await testBase.SendAndRecordAsync(request);
    }

    [When("該客戶端呼叫忘記密碼 API")]
    public async Task When該客戶端呼叫忘記密碼Api()
    {
        var request = CreateForgotPasswordRequest(this._currentIp, "forgot-diff-endpoint");
        await testBase.SendAndRecordAsync(request);
    }

    [Then("回應狀態碼應為非 429")]
    public void Then回應狀態碼應為非429()
    {
        Assert.NotNull(testBase.LastResponse);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, testBase.LastResponse!.StatusCode);
    }

    [Then("回應標頭應包含 \"([^\"]*)\"")]
    public void Then回應標頭應包含(string headerName)
    {
        Assert.NotNull(testBase.LastResponse);
        Assert.True(
            testBase.LastResponse!.Headers.Contains(headerName) || testBase.LastResponse.Content.Headers.Contains(headerName),
            $"回應標頭未包含預期的 '{headerName}'");
    }

    private static HttpRequestMessage CreateRequest(string api, string forwardedFor, string emailPrefix)
    {
        var request = api == "註冊"
            ? CreateRegisterRequest("unused", emailPrefix)
            : new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest($"{emailPrefix}-{Guid.NewGuid()}@1111.com.tw", "Wrong-P@ssw0rd!", null)),
            };
        request.Headers.Remove("X-Forwarded-For");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return request;
    }

    private static HttpRequestMessage CreateRegisterRequest(string clientIp, string emailPrefix)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
        {
            Content = JsonContent.Create(new RegisterRequest(
                $"{emailPrefix}-{Guid.NewGuid()}@1111.com.tw",
                "P@ssw0rd2026!",
                "P@ssw0rd2026!",
                "限速測試"
            )),
        };
        request.Headers.Add("X-Forwarded-For", clientIp);
        return request;
    }

    private static HttpRequestMessage CreateForgotPasswordRequest(string clientIp, string emailPrefix)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/forgot-password")
        {
            Content = JsonContent.Create(new ForgotPasswordRequest(
                $"{emailPrefix}-{Guid.NewGuid()}@1111.com.tw"
            )),
        };
        request.Headers.Add("X-Forwarded-For", clientIp);
        return request;
    }
}
