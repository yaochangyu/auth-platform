using System.Net.Http.Json;
using System.Text.RegularExpressions;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 社群登入的第二步：回呼導到登入頁帶票證，前端再走既有的 POST /api/v1/auth/login/two-factor。
public partial class SocialLoginSteps
{
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    [Given("^該會員已啟用 Authenticator 第二因子$")]
    public async Task Given已啟用Authenticator()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._currentEmail);
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = member.Id,
            ProtectedSecret = protector.Protect(TotpSecret),
            EnabledAt = testBase.TimeProvider.GetUtcNow(),
            CreatedAt = testBase.TimeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync();
    }

    [Given("^該會員已啟用 Email 驗證碼第二因子$")]
    public async Task Given已啟用EmailOtp()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._currentEmail);
        db.EmailOtpFactors.Add(new EmailOtpFactor { MemberId = member.Id, EnabledAt = testBase.TimeProvider.GetUtcNow() });
        await db.SaveChangesAsync();
    }

    [Then("^登入頁網址應帶有 social 為 \"([^\"]*)\" 與 challengeToken，且 returnUrl 為 \"([^\"]*)\"$")]
    public void Then登入頁帶票證(string social, string returnUrl)
    {
        var location = testBase.LastResponse!.Headers.Location!;
        Assert.Equal("https://member.1111.com.tw/login", location.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(social, query["social"]);
        Assert.Equal(returnUrl, query["returnUrl"]);
        this._challengeToken = query["challengeToken"];
        Assert.False(string.IsNullOrEmpty(this._challengeToken));
    }

    [Then("^登入頁網址應帶有 social 為 \"([^\"]*)\" 與 challengeToken，且沒有 returnUrl$")]
    public void Then登入頁帶票證沒有ReturnUrl(string social)
    {
        var query = QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query);
        Assert.Equal(social, query["social"]);
        Assert.False(query.ContainsKey("returnUrl"));
        this._challengeToken = query["challengeToken"];
        Assert.False(string.IsNullOrEmpty(this._challengeToken));
    }

    [Then("^登入頁網址應帶有可用二階段方式 \"([^\"]*)\" 與預設方式 \"([^\"]*)\"$")]
    public void Then登入頁帶可用二階段方式與預設方式(string methods, string defaultMethod)
    {
        var query = QueryHelpers.ParseQuery(testBase.LastResponse!.Headers.Location!.Query);
        Assert.Equal(methods, query["methods"].ToString());
        Assert.Equal(defaultMethod, query["defaultMethod"].ToString());
    }

    [When("^瀏覽器以 Authenticator 目前的驗證碼完成第二步$")]
    public Task When以目前驗證碼完成第二步() => this.CompleteSecondFactorAsync(new { code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow()) });

    [Given("^瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置$")]
    [When("^瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置$")]
    public Task When以目前驗證碼完成第二步並信任() =>
        this.CompleteSecondFactorAsync(new { code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow()), trustDevice = true });

    [When("^瀏覽器以錯誤的驗證碼完成第二步$")]
    public Task When以錯誤驗證碼完成第二步() => this.CompleteSecondFactorAsync(new { code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow().AddMinutes(10)) });

    [Given("^瀏覽器連續 (\\d+) 次以錯誤的驗證碼完成第二步$")]
    [When("^瀏覽器連續 (\\d+) 次以錯誤的驗證碼完成第二步$")]
    public async Task When連續錯誤(int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.CompleteSecondFactorAsync(new { code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow().AddMinutes(10)) });
        }
    }

    [When("^瀏覽器從 (\\d+) 個不同 IP 各以錯誤的驗證碼完成第二步$")]
    public async Task When多IP錯誤(int count)
    {
        testBase.Batch.Clear();
        for (var i = 0; i < count; i++)
        {
            await this.When從IP錯誤($"203.0.113.{140 + i}");
            testBase.Batch.Add(((int)testBase.LastResponse!.StatusCode, false));
        }
    }

    [When("^瀏覽器從 IP \"([^\"]*)\" 以錯誤的驗證碼完成第二步$")]
    public async Task When從IP錯誤(string ip)
    {
        var original = this._main.Ip;
        this._main.Ip = ip;
        await this.When以錯誤驗證碼完成第二步();
        this._main.Ip = original;
    }

    [When("^瀏覽器要求寄送 Email 驗證碼$")]
    public async Task When要求寄送EmailOtp()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login/two-factor/email-otp")
        {
            Content = JsonContent.Create(new { challengeToken = this._challengeToken }),
        };
        await testBase.RecordAsync(await this._main.SendAsync(this.Client, request));
    }

    [When("^瀏覽器以最近寄到的 Email 驗證碼完成第二步$")]
    public async Task When以Email驗證碼完成第二步()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == this._currentEmail && message.Subject == "二階段驗證碼")
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        await this.CompleteSecondFactorAsync(new { emailCode = Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value });
    }

    [Then("^第二步回應的 returnUrl 應為 \"([^\"]*)\"$")]
    public async Task Then第二步ReturnUrl(string expected) =>
        Assert.Equal(expected, (await testBase.LastResponse!.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("returnUrl").GetString());

    private async Task CompleteSecondFactorAsync(object factor)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(factor);
        var body = payload.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value);
        body["challengeToken"] = this._challengeToken;
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login/two-factor") { Content = JsonContent.Create(body) };
        var response = await this._main.SendAsync(this.Client, request);
        await testBase.RecordAsync(response);
        if (SessionCookieOf(response) is { } cookie)
        {
            scenarioContext.Set(cookie, "socialSessionCookie");
        }
    }
}
