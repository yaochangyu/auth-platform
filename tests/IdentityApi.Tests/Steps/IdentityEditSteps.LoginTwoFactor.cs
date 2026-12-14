using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 登入 2FA 挑戰（兩步登入）步驟。
public partial class IdentityEditSteps
{
    private readonly Dictionary<string, string> _challengeByEmail = new();
    private readonly Dictionary<string, string> _oldChallengeByEmail = new();
    private string? _loginSetCookie;
    private int _notedSessions;
    private int _notedAttempts;
    private string? _lastTrustedSetCookie;

    [Given("^記下會員 \"([^\"]*)\" 目前的 Session 數量與登入紀錄數量$")]
    public async Task Given記下數量(string email)
    {
        this._notedSessions = await this.SessionCountAsync(email);
        this._notedAttempts = await this.TotalAttemptsAsync(email);
    }

    [Then("^會員 \"([^\"]*)\" 的 Session 數量應與記下的相同$")]
    public async Task Then數量相同(string email) => Assert.Equal(this._notedSessions, await this.SessionCountAsync(email));

    [Then("^會員 \"([^\"]*)\" 的登入紀錄數量應與記下的相同$")]
    public async Task Then紀錄相同(string email) => Assert.Equal(this._notedAttempts, await this.TotalAttemptsAsync(email));

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入第一步$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When登入第一步(string email, string password) => this.LoginFirstStepAsync(email, this.A(email), password, null, null);

    [When("^會員 \"([^\"]*)\" 以手機 \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When手機登入第一步(string email, string phone, string password) => this.LoginFirstStepAsync(email, this.P(phone), password, null, null);

    [When("^會員 \"([^\"]*)\" 從 IP \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When從IP登入第一步(string email, string ip, string password) => this.LoginFirstStepAsync(email, this.A(email), password, null, ip);

    [Given("^會員 \"([^\"]*)\" 在 (\\d+) 天前曾從國家 \"([^\"]*)\" 以 \"([^\"]*)\"、\"([^\"]*)\" 裝置成功登入（兩步登入測試）$")]
    public async Task Given曾成功登入(string email, int days, string country, string device, string os)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        db.LoginAttempts.Add(new IdentityApi.Entities.LoginAttempt
        {
            Id = Guid.NewGuid(), MemberId = memberId, OccurredAt = testBase.TimeProvider.GetUtcNow().AddDays(-days), Succeeded = true,
            Method = "password", IpAddress = "203.0.113.101", CountryCode = country, DeviceType = device, OperatingSystem = os, Browser = "Chrome",
        });
        await db.SaveChangesAsync();
    }

    [Given("^會員 \"([^\"]*)\" 有一個尚未使用的 \"(註冊驗證|密碼重設)\" 權杖 \"([^\"]*)\"$")]
    public async Task Given其他用途權杖(string email, string purpose, string rawToken)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this.A(email));
        db.VerificationTokens.Add(new IdentityApi.Entities.VerificationToken
        {
            Id = Guid.NewGuid(), MemberId = member.Id, TokenHash = IdentityApi.Security.VerificationTokenHasher.Hash(rawToken),
            Purpose = purpose == "註冊驗證" ? IdentityApi.Entities.VerificationTokenPurpose.EmailVerification : IdentityApi.Entities.VerificationTokenPurpose.PasswordReset,
            ExpiresAt = testBase.TimeProvider.GetUtcNow().AddHours(24), CreatedAt = testBase.TimeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync();
    }

    [Then("^該信內容不應包含會員 \"([^\"]*)\" 的第 (\\d+) 組復原碼$")]
    public void Then信不含復原碼(string email, int index) => Assert.DoesNotContain(this._recoveryByEmail[email][index - 1], this._lastMailBody);

    [When("^會員 \"([^\"]*)\" 從 IP \"([^\"]*)\" 以票證與目前的驗證碼完成登入$")]
    public Task When從IP完成登入(string email, string ip) => this.CompleteLoginAsync(this._challengeByEmail[email], this.CodeNow(email), null, null, ip);

    [When("^會員 \"([^\"]*)\" 以票證與目前的驗證碼並帶回跳目標 \"([^\"]*)\" 完成登入$")]
    public Task When帶回跳完成登入(string email, string returnUrl) => this.CompleteLoginAsync(this._challengeByEmail[email], this.CodeNow(email), null, returnUrl);

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 並帶回跳目標 \"([^\"]*)\" 登入第一步$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 並帶回跳目標 \"([^\"]*)\" 登入第一步$")]
    public Task Given帶回跳登入第一步(string email, string password, string returnUrl) => this.LoginFirstStepAsync(email, this.A(email), password, returnUrl, null);

    [Given("^會員 \"([^\"]*)\" 以錯誤密碼連續 (\\d+) 次登入第一步$")]
    public async Task Given連續錯誤密碼(string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.LoginFirstStepAsync(email, this.A(email), "Wrong-P@ssw0rd!", null, null);
            Assert.Contains((int)testBase.LastResponse!.StatusCode, new[] { 401, 423 });
        }
    }

    [Given("^會員 \"([^\"]*)\" 記下目前的票證為舊票證$")]
    public void Given記下舊票證(string email) => this._oldChallengeByEmail[email] = this._challengeByEmail[email];

    [Given("^會員 \"([^\"]*)\" 以票證與目前的驗證碼完成登入$")]
    [When("^會員 \"([^\"]*)\" 以票證與目前的驗證碼完成登入$")]
    public Task When以目前驗證碼完成登入(string email) => this.CompleteLoginAsync(this._challengeByEmail[email], this.CodeNow(email), null);

    [When("^會員 \"([^\"]*)\" 再次以同一張票證與目前的驗證碼完成登入$")]
    public Task When再次以同一張票證(string email) => this.CompleteLoginAsync(this._challengeByEmail[email], this.CodeNow(email), null);

    [When("^會員 \"([^\"]*)\" 以舊票證與目前的驗證碼完成登入$")]
    public Task When以舊票證(string email) => this.CompleteLoginAsync(this._oldChallengeByEmail[email], this.CodeNow(email), null);

    [Given("^會員 \"([^\"]*)\" 以票證與驗證碼 \"([^\"]*)\" 完成登入$")]
    [When("^會員 \"([^\"]*)\" 以票證與驗證碼 \"([^\"]*)\" 完成登入$")]
    public Task When以指定驗證碼完成登入(string email, string code) => this.CompleteLoginAsync(this._challengeByEmail[email], code, null);

    [When("^會員 \"([^\"]*)\" 以票證與第 (\\d+) 組復原碼完成登入$")]
    public Task When以復原碼完成登入(string email, int index) =>
        this.CompleteLoginAsync(this._challengeByEmail[email], null, this._recoveryByEmail[email][index - 1]);

    [When("^會員 \"([^\"]*)\" 以票證與(小寫|去掉連字號|前後有空白)的第 (\\d+) 組復原碼完成登入$")]
    public Task When以變形復原碼完成登入(string email, string variant, int index)
    {
        var code = this._recoveryByEmail[email][index - 1];
        code = variant switch { "小寫" => code.ToLowerInvariant(), "去掉連字號" => code.Replace("-", string.Empty), _ => $"  {code} " };
        return this.CompleteLoginAsync(this._challengeByEmail[email], null, code);
    }

    [Given("^會員 \"([^\"]*)\" 以最新票證連續 (\\d+) 次輸入錯誤驗證碼$")]
    [When("^會員 \"([^\"]*)\" 以最新票證連續 (\\d+) 次輸入錯誤驗證碼$")]
    public async Task Given連續錯誤驗證碼(string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.CompleteLoginAsync(this._challengeByEmail[email], "000000", null);
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [When("^會員 \"([^\"]*)\" 以票證完成登入，驗證碼為 \"([^\"]*)\"，復原碼為 \"([^\"]*)\"$")]
    public Task When以欄位組合完成登入(string email, string code, string recovery) =>
        this.CompleteLoginAsync(this._challengeByEmail[email], code.Length == 0 ? null : code, recovery.Length == 0 ? null : recovery);

    [When("^使用者以票證 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 完成登入$")]
    public Task When以指定票證完成登入(string token, string code) => this.CompleteLoginAsync(token, code, null);

    [Then("^回應應為 2FA 挑戰，含票證、5 分鐘效期與 totp、recovery-code 兩種方式$")]
    public void Then挑戰內容()
    {
        var root = JsonDocument.Parse(this._lastRawBody).RootElement;
        Assert.True(root.GetProperty("twoFactorRequired").GetBoolean());
        Assert.Matches("^[0-9A-F]{64}$", root.GetProperty("challengeToken").GetString()!);
        Assert.Equal(300, root.GetProperty("expiresInSeconds").GetInt32());
        Assert.Equal(["totp", "recovery-code"], root.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToArray());
    }

    [Then("^回應不應發放 Session Cookie$")]
    public void Then沒有Cookie() => Assert.Null(this._loginSetCookie);

    [Then("^回應應發放 Session Cookie$")]
    public void Then有Cookie() => Assert.NotNull(this._loginSetCookie);

    [Then("^該 Session Cookie 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then以新Cookie取得個人檔案(int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._loginSetCookie!);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Then("^回應的回跳目標應為 \"([^\"]*)\"$")]
    public void Then回跳目標(string expected) =>
        Assert.Equal(expected, JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("returnUrl").GetString());

    [Then("^會員 \"([^\"]*)\" 的登入紀錄中應有 (\\d+) 筆成功且登入方式為 \"([^\"]*)\" 的紀錄$")]
    public async Task Then成功紀錄(string email, int count, string method) =>
        Assert.Equal(count, await this.AttemptCountAsync(email, true, null, method));

    [Then("^會員 \"([^\"]*)\" 的登入紀錄中應有 (\\d+) 筆失敗且原因為 \"([^\"]*)\" 登入方式為 \"([^\"]*)\" 的紀錄$")]
    public async Task Then失敗紀錄(string email, int count, string reason, string method) =>
        Assert.Equal(count, await this.AttemptCountAsync(email, false, reason, method));

    // ---- 內部 ----

    private async Task LoginFirstStepAsync(string email, string identifier, string password, string? returnUrl, string? ip, string? trustedCookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(identifier, password, returnUrl)),
        };
        if (trustedCookie is not null)
        {
            request.Headers.Add("Cookie", trustedCookie);
        }

        if (ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", ip);
        }

        await this.SendAndCaptureCookieAsync(request);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.Accepted)
        {
            this._challengeByEmail[email] = JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("challengeToken").GetString()!;
        }
    }

    [When("^會員 \"([^\"]*)\" 以同一張票證並行送出 10 次錯誤的驗證碼完成登入$")]
    public async Task When並行錯誤第二因子(string email)
    {
        var token = this._challengeByEmail[email];
        var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login/two-factor")
            {
                Content = JsonContent.Create(new { challengeToken = token, code = "000000" }),
            };
            using var response = await testBase.Client.SendAsync(request);
            return (int)response.StatusCode;
        }));
        this._reentryConcurrentStatuses.Clear();
        this._reentryConcurrentStatuses.AddRange(statuses);
    }

    private async Task CompleteLoginAsync(string token, string? code, string? recovery, string? returnUrl = null, string? ip = null, string? emailCode = null, bool trustDevice = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login/two-factor")
        {
            Content = JsonContent.Create(new { challengeToken = token, code, recoveryCode = recovery, emailCode, trustDevice, returnUrl }),
        };
        if (ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", ip);
        }

        await this.SendAndCaptureCookieAsync(request);
    }

    private async Task SendAndCaptureCookieAsync(HttpRequestMessage request)
    {
        await this.SendAsync(request, null, null);
        var setCookies = testBase.LastResponse!.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        this._loginSetCookie = setCookies.FirstOrDefault(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal))?.Split(';')[0].Trim();
        this._lastTrustedSetCookie = setCookies.FirstOrDefault(value => value.StartsWith("trusted_device=", StringComparison.Ordinal));
    }

    private async Task<int> SessionCountAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        return await db.Sessions.CountAsync(session => session.MemberId == memberId);
    }

    private async Task<int> TotalAttemptsAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        return await db.LoginAttempts.CountAsync(attempt => attempt.MemberId == memberId);
    }

    private async Task<int> AttemptCountAsync(string email, bool succeeded, string? reason, string? method)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        return await db.LoginAttempts.CountAsync(attempt =>
            attempt.MemberId == memberId
            && attempt.Succeeded == succeeded
            && (reason == null || attempt.FailureReason == reason)
            && (method == null || attempt.Method == method));
    }
}
