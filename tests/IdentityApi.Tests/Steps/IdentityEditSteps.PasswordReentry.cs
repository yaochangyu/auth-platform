using System.Net.Http.Json;
using IdentityApi.Contracts;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 重新輸入密碼的敏感操作：輸錯密碼計入鎖定並限流（#79）。
public partial class IdentityEditSteps
{
    private const string ReentryOperations = "改密碼|登出所有裝置|變更手機|申請變更 Email|綁定 Authenticator|寄出 Email 驗證碼|關閉二階段驗證|重新產生復原碼|解除 Email 驗證碼";

    [Given("^會員 \"([^\"]*)\" 以錯誤密碼呼叫 \"(" + ReentryOperations + ")\" (\\d+) 次$")]
    [When("^會員 \"([^\"]*)\" 以錯誤密碼呼叫 \"(" + ReentryOperations + ")\" (\\d+) 次$")]
    public async Task When以錯誤密碼呼叫(string email, string operation, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.CallReentryAsync(email, operation, "Wrong-P@ssw0rd!");
        }
    }

    [When("^會員 \"([^\"]*)\" 以正確密碼呼叫 \"(" + ReentryOperations + ")\"$")]
    public Task When以正確密碼呼叫(string email, string operation) => this.CallReentryAsync(email, operation, "P@ssw0rd2026!");

    [Given("^以 Email \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入 (\\d+) 次$")]
    public async Task Given登入多次(string email, string password, int times)
    {
        for (var i = 0; i < times; i++)
        {
            using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(this.A(email), password, null));
            Assert.Equal(401, (int)response.StatusCode);
        }
    }

    private readonly List<int> _reentryConcurrentStatuses = new();

    [When("^會員 \"([^\"]*)\" 並行以錯誤密碼呼叫 \"登出所有裝置\" 10 次$")]
    public async Task When並行錯誤密碼(string email)
    {
        var cookie = this._cookieByEmail[email];
        var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
            {
                Content = JsonContent.Create(new { currentPassword = "Wrong-P@ssw0rd!" }),
            };
            request.Headers.Add("Cookie", cookie);
            using var response = await testBase.Client.SendAsync(request);
            return (int)response.StatusCode;
        }));
        this._reentryConcurrentStatuses.Clear();
        this._reentryConcurrentStatuses.AddRange(statuses);
    }

    [Then("^並行的回應中狀態碼 (\\d+) 應有 (\\d+) 次$")]
    public void Then並行狀態碼次數(int status, int count) =>
        Assert.Equal(count, this._reentryConcurrentStatuses.Count(code => code == status));

    private Task CallReentryAsync(string email, string operation, string password)
    {
        var cookie = this._cookieByEmail[email];
        return operation switch
        {
            "改密碼" => this.PostJsonAsync("/api/v1/member/password", new { currentPassword = password, newPassword = "N3wP@ssw0rd2026!", confirmPassword = "N3wP@ssw0rd2026!" }, cookie, null, HttpMethod.Put),
            "登出所有裝置" => this.PostJsonAsync("/api/v1/member/sessions/logout-all", new { currentPassword = password }, cookie, null),
            "變更手機" => this.PostJsonAsync("/api/v1/member/phone", new { phoneNumber = "0911222333", code = "123456", currentPassword = password }, cookie, null, HttpMethod.Put),
            "申請變更 Email" => this.PostJsonAsync("/api/v1/member/email-change", new { newEmail = this.A("reentry-new@example.com"), currentPassword = password }, cookie, null),
            "綁定 Authenticator" => this.PostJsonAsync("/api/v1/member/two-factor/totp/setup", new { currentPassword = password }, cookie, null),
            "關閉二階段驗證" => this.PostJsonAsync("/api/v1/member/two-factor/disable", new { currentPassword = password, code = "123456" }, cookie, null),
            "重新產生復原碼" => this.PostJsonAsync("/api/v1/member/two-factor/recovery-codes", new { currentPassword = password, code = "123456" }, cookie, null),
            "解除 Email 驗證碼" => this.PostJsonAsync("/api/v1/member/two-factor/email-otp/disable", new { currentPassword = password, emailCode = "123456" }, cookie, null),
            _ => this.PostJsonAsync("/api/v1/member/two-factor/email-otp/send", new { currentPassword = password, purpose = "enable" }, cookie, null),
        };
    }
}
