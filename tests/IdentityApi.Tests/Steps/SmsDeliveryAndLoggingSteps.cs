using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using IdentityApi.Contracts;
using IdentityApi.Email;
using IdentityApi.Sms;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public sealed partial class SmsDeliveryAndLoggingSteps : IDisposable
{
    private WebApplicationFactory<Program>? _factory;
    private IdentityApiWebApplicationFactory? _baseFactory;
    private HttpClient? _client;
    private HttpResponseMessage? _response;
    private string _responseBody = string.Empty;
    private string? _lastSentOtp;
    private string? _tempKeyDir;

    public void Dispose()
    {
        this._response?.Dispose();
        this._client?.Dispose();
        this._factory?.Dispose();
        this._baseFactory?.Dispose();
        if (this._tempKeyDir is not null && Directory.Exists(this._tempKeyDir))
        {
            Directory.Delete(this._tempKeyDir, recursive: true);
        }
    }

    [Given("測試伺服器設定為使用三竹簡訊，且閘道發生 \"([^\"]*)\"")]
    public void Given三竹閘道發生故障(string faultType)
    {
        // 故障訊息與回應本文帶上本次請求的門號，模擬上游把收件人夾帶回來
        Func<string, Exception>? fault = faultType switch
        {
            "HTTP 500" => null,
            "逾時" => phone => new TaskCanceledException($"Timed out calling MitakeSecret gateway for {phone}", new TimeoutException()),
            "連線失敗" => phone => new HttpRequestException(HttpRequestError.ConnectionError, $"MitakeSecret refused {phone}"),
            _ => throw new ArgumentOutOfRangeException(nameof(faultType), faultType, null),
        };
        this.SetupMitakeFactory(HttpStatusCode.InternalServerError, "MitakeSecret_500_Body_{phone}", fault);
    }

    [Given("測試伺服器設定為使用三竹簡訊，且閘道回應狀態為 \"([^\"]*)\"")]
    public void Given三竹閘道回應失敗(string rawBody)
    {
        var body = rawBody.Replace("\\n", "\n");
        this.SetupMitakeFactory(HttpStatusCode.OK, body);
    }

    [Given("測試伺服器設定為使用三竹簡訊，且閘道回應成功")]
    public void Given三竹閘道回應成功()
    {
        this.SetupMitakeFactory(HttpStatusCode.OK, "[#001]\nmsgid=99001\nstatuscode=1\n");
    }

    [Given("測試伺服器注入會拋出未預期例外 \"([^\"]*)\" 的簡訊發送器")]
    public void Given注入未預期例外發送器(string secretDetail)
    {
        this._baseFactory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString);
        this._factory = this._baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISmsSender>();
                services.AddSingleton<ISmsSender>(new ThrowingSmsSender(new NotSupportedException(secretDetail)));
            });
        });
        this._client = this._factory.CreateClient();
    }

    [Given("測試伺服器以 \"([^\"]*)\" 環境啟動並設定 Email 與 Sms Provider 為 Logging")]
    public void Given非開發環境Logging設定(string environment)
    {
        this._tempKeyDir = Path.Combine(Path.GetTempPath(), $"dp-keys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this._tempKeyDir);
        this._baseFactory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString);
        this._factory = this._baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Auth:DataProtectionKeyDirectory", this._tempKeyDir);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Provider"] = "Logging",
                ["Sms:Provider"] = "Logging",
            }));
        });
        this._client = this._factory.CreateClient();
    }

    [When("請求以三竹簡訊發送驗證碼至手機 \"([^\"]*)\"")]
    public async Task When請求發送簡訊(string phoneNumber)
    {
        this._response = await this._client!.PostAsJsonAsync(
            "/api/v1/auth/send-sms-otp",
            new SendSmsOtpRequest(phoneNumber));
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Then("簡訊端點回應狀態碼應為 (\\d+)")]
    public void Then簡訊端點狀態碼應為(int expected)
    {
        Assert.NotNull(this._response);
        Assert.Equal(expected, (int)this._response!.StatusCode);
    }

    [Then("簡訊端點錯誤回應類型應為 \"([^\"]*)\" 且標題應為 \"([^\"]*)\"")]
    public void Then簡訊端點錯誤回應類型與標題(string expectedType, string expectedTitle)
    {
        using var doc = JsonDocument.Parse(this._responseBody);
        Assert.Equal(expectedType, doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(expectedTitle, doc.RootElement.GetProperty("title").GetString());
    }

    [Then("簡訊端點錯誤回應類型不應為 \"([^\"]*)\"")]
    public void Then簡訊端點錯誤回應類型不應為(string unexpectedType)
    {
        if (string.IsNullOrWhiteSpace(this._responseBody))
        {
            return;
        }

        using var doc = JsonDocument.Parse(this._responseBody);
        if (doc.RootElement.TryGetProperty("type", out var typeProp))
        {
            Assert.NotEqual(unexpectedType, typeProp.GetString());
        }
    }

    [Then("簡訊端點錯誤回應應包含有效的 traceId")]
    public void Then簡訊端點錯誤回應包含TraceId()
    {
        using var doc = JsonDocument.Parse(this._responseBody);
        Assert.True(doc.RootElement.TryGetProperty("traceId", out var traceIdProp));
        Assert.False(string.IsNullOrWhiteSpace(traceIdProp.GetString()));
    }

    [Then("簡訊端點錯誤回應不應包含 \"([^\"]*)\" 或 \"([^\"]*)\" 或 \"([^\"]*)\"")]
    public void Then簡訊端點錯誤回應不應包含敏感文字(string first, string second, string third)
    {
        Assert.DoesNotContain(first, this._responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(second, this._responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(third, this._responseBody, StringComparison.OrdinalIgnoreCase);
    }

    [Then("簡訊端點錯誤回應不應包含 \"([^\"]*)\"")]
    public void Then簡訊端點錯誤回應不應包含(string forbidden)
    {
        Assert.DoesNotContain(forbidden, this._responseBody, StringComparison.OrdinalIgnoreCase);
    }

    [Then("簡訊相關日誌不應包含手機號碼 \"([^\"]*)\"")]
    public void Then日誌不應包含手機號碼(string phoneNumber)
    {
        Assert.All(this._baseFactory!.Logs, log =>
            Assert.False(log.ContainsText(phoneNumber), $"日誌（含訊息/屬性/Scope/例外）不應包含手機號碼 {phoneNumber}：{log.Message} / {log.Exception}"));
    }

    [Then("簡訊相關日誌不應包含回應本文 \"([^\"]*)\"")]
    public void Then日誌不應包含回應本文(string fragment)
    {
        Assert.All(this._baseFactory!.Logs, log =>
            Assert.False(log.ContainsText(fragment), $"日誌（含訊息/屬性/Scope/例外）不應包含回應本文 {fragment}：{log.Message} / {log.Exception}"));
    }

    [Then("簡訊相關日誌應記錄成功發送狀態碼 \"([^\"]*)\"")]
    public void Then日誌應記錄成功狀態碼(string statusCode)
    {
        Assert.Contains(this._baseFactory!.Logs, log =>
            log.Message.Contains(statusCode, StringComparison.Ordinal)
            && log.Message.Contains("三竹簡訊", StringComparison.Ordinal));
    }

    [Then("簡訊相關日誌不應包含本次發送的簡訊驗證碼")]
    public void Then日誌不應包含簡訊驗證碼()
    {
        Assert.False(string.IsNullOrEmpty(this._lastSentOtp));
        Assert.All(this._baseFactory!.Logs, log =>
            Assert.False(log.ContainsText(this._lastSentOtp!), $"日誌（含訊息/屬性/Scope/例外）不應包含簡訊驗證碼：{log.Message} / {log.Exception}"));
    }

    [Then("測試伺服器應記錄包含 \"([^\"]*)\" 的 Error 等級日誌")]
    public void Then應記錄Error日誌(string expectedDetail)
    {
        Assert.Contains(this._baseFactory!.Logs, log =>
            log.Level == LogLevel.Error
            && log.Exception is NotSupportedException
            && log.Exception.Message.Contains(expectedDetail, StringComparison.Ordinal));
    }

    [Then("解析出的 IEmailSender 應為 SmtpEmailSender")]
    public void ThenIEmailSender應為Smtp()
    {
        using var scope = this._factory!.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        Assert.IsType<SmtpEmailSender>(sender);
    }

    [Then("解析出的 ISmsSender 應為 MitakeSmsSender")]
    public void ThenISmsSender應為Mitake()
    {
        using var scope = this._factory!.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISmsSender>();
        Assert.IsType<MitakeSmsSender>(sender);
    }

    [Then("測試伺服器應記錄提及 \"([^\"]*)\" 的 Warning 回退日誌")]
    public void Then應記錄Warning回退日誌(string sender)
    {
        Assert.Contains(this._baseFactory!.Logs, log =>
            log.Level == LogLevel.Warning && log.Message.Contains(sender, StringComparison.Ordinal));
    }

    [Then("簡訊失敗應只記錄一筆 Error 日誌，且屬性 \"([^\"]*)\" 為 \"([^\"]*)\"")]
    public void Then簡訊失敗只記一筆(string property, string expected)
    {
        var entry = Assert.Single(this._baseFactory!.Logs, log =>
            log.Level >= LogLevel.Warning && log.Message.Contains("簡訊", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(expected, entry.Properties.SingleOrDefault(p => p.Key == property).Value?.ToString());
    }

    private void SetupMitakeFactory(HttpStatusCode statusCode, string responseBody, Func<string, Exception>? fault = null)
    {
        this._baseFactory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString);
        this._factory = this._baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Sms:Provider"] = "Mitake",
                ["MitakeSms:EndpointUrl"] = "https://mitake.invalid/api/mtk/SmSend",
            }));
            builder.ConfigureServices(services =>
            {
                services.AddHttpClient<MitakeSmsSender>()
                    .ConfigurePrimaryHttpMessageHandler(() => new StubMitakeHandler(
                        statusCode,
                        responseBody,
                        otp => this._lastSentOtp = otp,
                        fault));
            });
        });
        this._client = this._factory.CreateClient();
    }

    private sealed class ThrowingSmsSender(Exception exception) : ISmsSender
    {
        public Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken) =>
            Task.FromException(exception);
    }

    private sealed class StubMitakeHandler(
        HttpStatusCode statusCode,
        string responseBody,
        Action<string?> onOtpCaptured,
        Func<string, Exception>? fault = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var parsed = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
            var phone = parsed["dstaddr"]!;
            if (fault is not null)
            {
                throw fault(phone);
            }

            var match = OtpCodeRegex().Match(parsed["smbody"]!);
            if (match.Success)
            {
                onOtpCaptured(match.Value);
            }

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody.Replace("{phone}", phone), Encoding.UTF8, "text/plain"),
            };
        }
    }

    [GeneratedRegex(@"\b\d{6}\b")]
    private static partial Regex OtpCodeRegex();
}
