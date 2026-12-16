using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 社群登入建立的無密碼會員設定密碼：以社群登入取得的 Session Cookie 呼叫需要登入的端點。
public partial class SocialLoginSteps
{
    private readonly Dictionary<string, string> _sessions = [];
    private string? _oldSetPasswordCode;
    private string? _stampBefore;

    [Given("^以另一個瀏覽器以 \"([^\"]*)\" 社群登入並在提供者端同意$")]
    public Task Given另一個瀏覽器社群登入(string provider) => this.LoginAsync(this.FreshBrowser(), provider, null);

    [Given("^記下目前的社群 Session 為 \"([^\"]*)\"$")]
    public void Given記下Session(string name)
    {
        this._sessions[name] = scenarioContext.Get<string>("socialSessionCookie");

        // 既有的 Session／OAuth 步驟以 scenarioContext 的 email 辨識「該會員」。
        scenarioContext.Set(this._currentEmail, "email");
    }

    [Given("^該會員有一個信任裝置$")]
    public async Task Given有信任裝置()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._currentEmail);
        db.TrustedDevices.Add(new TrustedDevice
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAt = testBase.TimeProvider.GetUtcNow(),
            ExpiresAt = testBase.TimeProvider.GetUtcNow().AddDays(30),
        });
        await db.SaveChangesAsync();
    }

    [Then("^該會員應沒有任何信任裝置$")]
    public async Task Then沒有信任裝置()
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(0, await db.TrustedDevices.CountAsync(device => device.MemberId == member.Id));
    }

    [Given("^記下該會員目前的 Security Stamp$")]
    public async Task Given記下Stamp() => this._stampBefore = (await this.FindMemberAsync(this._currentEmail)).SecurityStamp;

    [Then("^該會員的 Security Stamp 應已改變$")]
    public async Task ThenStamp已改變() => Assert.NotEqual(this._stampBefore, (await this.FindMemberAsync(this._currentEmail)).SecurityStamp);

    [Given("^以 Session \"([^\"]*)\" 已寄送設定密碼驗證碼$")]
    public async Task Given已寄送(string session)
    {
        await this.SessionSendAsync(session, HttpMethod.Post, "/api/v1/member/password/set-code", null);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^以 Session \"([^\"]*)\" 寄送設定密碼驗證碼$")]
    public Task When寄送(string session) => this.SessionSendAsync(session, HttpMethod.Post, "/api/v1/member/password/set-code", null);

    [Given("^以 Session \"([^\"]*)\" 已設定密碼為 \"([^\"]*)\"$")]
    [When("^以 Session \"([^\"]*)\" 已設定密碼為 \"([^\"]*)\"$")]
    public async Task Given已設定密碼(string session, string password)
    {
        await this.SessionSendAsync(session, HttpMethod.Post, "/api/v1/member/password/set-code", null);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
        await this.SetPasswordAsync(session, await this.LatestSetPasswordCodeAsync(this._currentEmail), password, password);
        Assert.Equal(204, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^以 Session \"([^\"]*)\" 以最近寄到的設定密碼驗證碼與新密碼 \"([^\"]*)\" 設定密碼$")]
    public async Task When以最近的碼設定密碼(string session, string password) =>
        await this.SetPasswordAsync(session, await this.LatestSetPasswordCodeAsync(this._currentEmail), password, password);

    [When("^以 Session \"([^\"]*)\" 以最近寄到的設定密碼驗證碼、新密碼 \"([^\"]*)\" 與確認密碼 \"([^\"]*)\" 設定密碼$")]
    public async Task When以最近的碼與確認密碼設定(string session, string password, string confirm) =>
        await this.SetPasswordAsync(session, await this.LatestSetPasswordCodeAsync(this._currentEmail), password, confirm);

    [When("^以 Session \"([^\"]*)\" 以驗證碼 \"([^\"]*)\" 與新密碼 \"([^\"]*)\" 設定密碼$")]
    public Task When以指定碼設定密碼(string session, string code, string password) => this.SetPasswordAsync(session, code, password, password);

    [When("^以 Session \"([^\"]*)\" 以舊碼與新密碼 \"([^\"]*)\" 設定密碼$")]
    public Task When以舊碼設定密碼(string session, string password) => this.SetPasswordAsync(session, this._oldSetPasswordCode!, password, password);

    [When("^以 Session \"([^\"]*)\" 連續 (\\d+) 次以錯誤的驗證碼設定密碼$")]
    public async Task When連續錯誤(string session, int times)
    {
        var real = await this.LatestSetPasswordCodeAsync(this._currentEmail);
        var wrong = real == "000000" ? "111111" : "000000";
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.SetPasswordAsync(session, wrong, "N3wP@ssw0rd2026!", "N3wP@ssw0rd2026!");
            Assert.Equal(400, (int)testBase.LastResponse!.StatusCode);
        }
    }

    [Given("^記下最近寄到 \"([^\"]*)\" 的設定密碼驗證碼為舊碼$")]
    public async Task Given記下舊的設定密碼碼(string email) => this._oldSetPasswordCode = await this.LatestSetPasswordCodeAsync(email);

    [Then("^應寄出一封設定密碼驗證碼信到 \"([^\"]*)\"$")]
    public async Task Then寄出設定密碼信(string email) => Assert.Equal(1, await this.SetPasswordMailCountAsync(email));

    [Then("^不應寄出任何設定密碼驗證碼信到 \"([^\"]*)\"$")]
    public async Task Then沒寄設定密碼信(string email) => Assert.Equal(0, await this.SetPasswordMailCountAsync(email));

    [When("^沒有登入的使用者寄送設定密碼驗證碼$")]
    public async Task When未登入寄送() =>
        await testBase.RecordAsync(await this.Client.PostAsync("/api/v1/member/password/set-code", null));

    [When("^沒有登入的使用者以驗證碼 \"([^\"]*)\" 與新密碼 \"([^\"]*)\" 設定密碼$")]
    public async Task When未登入設定(string code, string password) =>
        await testBase.RecordAsync(await this.Client.PostAsJsonAsync("/api/v1/member/password/set", new { code, newPassword = password, confirmPassword = password }));

    [Then("^以 Session \"([^\"]*)\" 查詢會員資料應回 (\\d+)$")]
    public async Task Then以Session查詢(string session, int status)
    {
        await this.SessionSendAsync(session, HttpMethod.Get, "/api/v1/member/profile", null);
        Assert.Equal(status, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^以 Session \"([^\"]*)\" 呼叫 (\\w+) (\\S+)，內容為 (.+)$")]
    public Task When以Session呼叫(string session, string method, string path, string body) =>
        this.SessionSendAsync(session, new HttpMethod(method), path, body);

    [Then("^回應的錯誤類型應為 \"([^\"]*)\"$")]
    public async Task Then錯誤類型(string type) =>
        Assert.Equal(type, (await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());

    [Then("^該會員應已設定密碼$")]
    public async Task Then已設定密碼() => Assert.False(string.IsNullOrEmpty((await this.FindMemberAsync(this._currentEmail)).PasswordHash));

    [Then("^該會員應沒有設定密碼$")]
    public async Task Then沒有設定密碼() => Assert.Null((await this.FindMemberAsync(this._currentEmail)).PasswordHash);

    [Then("^該會員的密碼應仍可用 \"([^\"]*)\" 登入$")]
    public async Task Then密碼仍可登入(string password)
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        Assert.Equal(PasswordVerificationResult.Success, new PasswordHasher<Member>().VerifyHashedPassword(member, member.PasswordHash!, password));
    }

    [Then("^該會員應沒有任何登入失敗紀錄$")]
    public async Task Then沒有失敗紀錄()
    {
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(0, await db.LoginAttempts.CountAsync(attempt => attempt.MemberId == member.Id && attempt.FailureReason != null));
    }

    [When("^使用者以 Email \"([^\"]*)\" 申請重設密碼$")]
    public async Task When申請重設密碼(string email) =>
        await testBase.RecordAsync(await this.Client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email }));

    [When("^使用者以最近寄到的重設密碼連結與新密碼 \"([^\"]*)\" 重設密碼$")]
    public async Task When以連結重設密碼(string password)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == this._currentEmail && message.Subject == "重設您的密碼")
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        var token = Regex.Match(body, @"token=([^\s&]+)").Groups[1].Value;
        await testBase.RecordAsync(await this.Client.PostAsJsonAsync("/api/v1/auth/reset-password", new { verificationToken = token, newPassword = password, confirmPassword = password }));
    }

    private async Task SetPasswordAsync(string session, string code, string password, string confirm) =>
        await this.SessionSendAsync(session, HttpMethod.Post, "/api/v1/member/password/set", JsonSerializer.Serialize(new { code, newPassword = password, confirmPassword = confirm }));

    private async Task SessionSendAsync(string session, HttpMethod method, string path, string? jsonBody)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", this._sessions[session]);
        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        var response = await this.Client.SendAsync(request);
        await testBase.RecordAsync(response);

        // 回應重新發行 Session Cookie（例如設定密碼後帶新的 Security Stamp）時，這個 Session 之後改用新的。
        if (SessionCookieOf(response) is { } reissued)
        {
            this._sessions[session] = reissued;
        }
    }

    private async Task<string> LatestSetPasswordCodeAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == email && message.Subject == SetPasswordHandler.MailSubject)
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        return Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value;
    }

    private async Task<int> SetPasswordMailCountAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.OutboxMessages.CountAsync(message => message.ToEmail == email && message.Subject == SetPasswordHandler.MailSubject);
    }
}
