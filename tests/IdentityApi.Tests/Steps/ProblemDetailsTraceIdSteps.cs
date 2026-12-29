using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public sealed class ProblemDetailsTraceIdSteps(PostgreSqlTestBase testBase)
{
    private HttpResponseMessage? _response;
    private string _responseBody = string.Empty;
    private string? _sessionCookie;
    private string? _changeToken;

    [Given("系統已存在密碼已到期的會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public async Task Given密碼到期會員(string email, string password)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var entity = await db.Members.SingleAsync(m => m.Id == member.Id);
        entity.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-200);
        await db.SaveChangesAsync();
    }

    [When("該會員嘗試在密碼到期狀態下登入並取得 changeToken")]
    public async Task When密碼到期登入()
    {
        this._response = await testBase.Client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("expired-trace@1111.com.tw", "P@ssw0rd2026!", null));
        testBase.LastResponse = this._response;
        this._responseBody = await this._response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(this._responseBody);
        if (doc.RootElement.TryGetProperty("changeToken", out var tokenProp))
        {
            this._changeToken = tokenProp.GetString();
        }
    }

    [When("該會員在密碼到期變更端點漏填目前密碼")]
    public async Task When到期變更漏填目前密碼()
    {
        this._response = await testBase.Client.PostAsJsonAsync(
            "/api/v1/auth/expired-password",
            new { changeToken = this._changeToken, currentPassword = (string?)null, newPassword = "N3wP@ssw0rd2026!" });
        testBase.LastResponse = this._response;
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Given("系統已存在沒有密碼的社群會員 \"([^\"]*)\" 並已登入")]
    public async Task Given無密碼會員已登入(string email)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, "P@ssw0rd2026!");
        this._sessionCookie = await this.LoginForCookieAsync(email, "P@ssw0rd2026!");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var entity = await db.Members.SingleAsync(m => m.Id == member.Id);
        entity.PasswordHash = string.Empty;
        await db.SaveChangesAsync();
    }

    [When("該會員呼叫變更手機端點但帳號尚未設定密碼")]
    public async Task When無密碼呼叫變更手機()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/phone")
        {
            Content = JsonContent.Create(new { currentPassword = "AnyPassword1!", phoneNumber = "0912345678", code = "123456" }),
        };
        request.Headers.Add("Cookie", this._sessionCookie);
        this._response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = this._response;
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Given("系統已存在密碼已到期的會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\" 並已建立密碼登入 Session")]
    public async Task Given密碼到期會員已登入Session(string email, string password)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, password);
        this._sessionCookie = await this.LoginForCookieAsync(email, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var entity = await db.Members.SingleAsync(m => m.Id == member.Id);
        entity.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-200);
        await db.SaveChangesAsync();
    }

    [When("該密碼到期會員呼叫受密碼到期保護的變更手機端點")]
    public async Task When密碼到期呼叫變更手機()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/phone")
        {
            Content = JsonContent.Create(new { currentPassword = "P@ssw0rd2026!", phoneNumber = "0912345678", code = "123456" }),
        };
        request.Headers.Add("Cookie", this._sessionCookie);
        this._response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = this._response;
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Given("系統已存在尚未啟用二階段驗證的超級管理員 \"([^\"]*)\"，密碼為 \"([^\"]*)\" 並已登入")]
    public async Task Given未啟用2FA超級管理員(string email, string password)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Active, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var entity = await db.Members.SingleAsync(m => m.Id == member.Id);
        entity.Role = MemberRoles.SuperAdmin;
        await db.SaveChangesAsync();
        this._sessionCookie = await this.LoginForCookieAsync(email, password);
    }

    private async Task<string> LoginForCookieAsync(string email, string password)
    {
        using var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password, null));
        res.EnsureSuccessStatusCode();
        return res.Headers.GetValues("Set-Cookie").First();
    }

    [When("該超級管理員呼叫受二階段驗證保護的個人資料端點")]
    public async Task When超級管理員呼叫受保護端點()
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/member/profile")
        {
            Content = JsonContent.Create(new { displayName = "Test" }),
        };
        request.Headers.Add("Cookie", this._sessionCookie);
        this._response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = this._response;
        this._responseBody = await this._response.Content.ReadAsStringAsync();
    }

    [Then("最新錯誤回應應包含有效的 traceId")]
    public void Then最新錯誤回應包含TraceId()
    {
        using var doc = JsonDocument.Parse(this._responseBody);
        Assert.True(
            doc.RootElement.TryGetProperty("traceId", out var traceIdProp) && !string.IsNullOrWhiteSpace(traceIdProp.GetString()),
            $"預期回應包含非空 traceId，實際回應：{this._responseBody}");
    }
}
