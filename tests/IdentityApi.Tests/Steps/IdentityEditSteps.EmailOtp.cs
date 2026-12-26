using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// Email 驗證碼（第二因子）步驟。
public partial class IdentityEditSteps
{
    private const string EmailOtpSubject = "二階段驗證碼";
    private readonly Dictionary<string, string> _oldEmailCodeByEmail = new();

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 寄出 \"(啟用|驗證)\" 用的 Email 驗證碼$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 寄出 \"(啟用|驗證)\" 用的 Email 驗證碼$")]
    public Task When寄出Email驗證碼(string email, string password, string purpose) =>
        this.PostJsonAsync($"{TwoFactorBase}/email-otp/send", new { currentPassword = password, purpose = purpose == "啟用" ? "enable" : "verify" }, this._cookieByEmail[email], null);

    [Given("^會員 \"([^\"]*)\" 輸入最近寄到的 Email 驗證碼綁定$")]
    [When("^會員 \"([^\"]*)\" 輸入最近寄到的 Email 驗證碼綁定$")]
    public async Task When以最近驗證碼綁定(string email) => await this.EnableEmailOtpAsync(email, await this.RecentEmailCodeAsync(email));

    [When("^會員 \"([^\"]*)\" 輸入舊的 Email 驗證碼綁定$")]
    public Task When以舊驗證碼綁定(string email) => this.EnableEmailOtpAsync(email, this._oldEmailCodeByEmail[email]);

    [Given("^會員 \"([^\"]*)\" 輸入 Email 驗證碼 \"([^\"]*)\" 綁定$")]
    [When("^會員 \"([^\"]*)\" 輸入 Email 驗證碼 \"([^\"]*)\" 綁定$")]
    public Task When以指定驗證碼綁定(string email, string code) => this.EnableEmailOtpAsync(email, code);

    [Given("^會員 \"([^\"]*)\" 連續 (\\d+) 次輸入 Email 驗證碼 \"([^\"]*)\" 綁定$")]
    public async Task Given連續錯誤綁定(string email, int times, string code)
    {
        for (var i = 0; i < times; i++)
        {
            await this.EnableEmailOtpAsync(email, code);
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [Given("^會員 \"([^\"]*)\" 記下最近寄到的 Email 驗證碼為舊驗證碼$")]
    public async Task Given記下舊驗證碼(string email) => this._oldEmailCodeByEmail[email] = await this.RecentEmailCodeAsync(email);

    [Given("^會員 \"([^\"]*)\" 已綁定 Email 驗證碼$")]
    public async Task Given已綁定Email驗證碼(string email)
    {
        await this.When寄出Email驗證碼(email, "P@ssw0rd2026!", "啟用");
        Assert.Equal(HttpStatusCode.NoContent, testBase.LastResponse!.StatusCode);
        await this.When以最近驗證碼綁定(email);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
        // 之後的寄碼不要被每分鐘 1 封的限制擋住。
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(61));
    }

    [Given("^會員 \"([^\"]*)\" 的第二因子設定為 \"(只有 Authenticator|只有 Email|兩者皆有)\"$")]
    public async Task Given第二因子設定(string email, string setup)
    {
        if (setup != "只有 Email")
        {
            await this.Given已啟用(email);
        }

        if (setup != "只有 Authenticator")
        {
            await this.Given已綁定Email驗證碼(email);
        }
    }

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與最近寄到的 Email 驗證碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與最近寄到的 Email 驗證碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    public async Task When以最近Email驗證碼操作(string email, string password, string action) =>
        await this.ManageAsync(email, action, new { currentPassword = password, emailCode = await this.RecentEmailCodeAsync(email) });

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與 Email 驗證碼 \"([^\"]*)\" \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    public Task When以指定Email驗證碼操作(string email, string password, string code, string action) =>
        this.ManageAsync(email, action, new { currentPassword = password, emailCode = code });

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與 Email 驗證碼 \"([^\"]*)\" \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\" 連續 (\\d+) 次$")]
    public async Task When連續錯誤操作(string email, string password, string code, string action, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.ManageAsync(email, action, new { currentPassword = password, emailCode = code });
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組復原碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組復原碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    public Task When以復原碼操作(string email, string password, int index, string action) =>
        this.ManageAsync(email, action, new { currentPassword = password, recoveryCode = this._recoveryByEmail[email][index - 1] });

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與目前的驗證碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與目前的驗證碼 \"(解除 Email 驗證碼|關閉 Authenticator|重新產生復原碼)\"$")]
    public Task When以目前驗證碼操作(string email, string password, string action) =>
        this.ManageAsync(email, action, new { currentPassword = password, code = this.CodeNow(email) });

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 同時提供 Authenticator 驗證碼與 Email 驗證碼 \"([^\"]*)\"$")]
    public Task When同時提供(string email, string password, string emailCode) =>
        this.ManageAsync(email, "重新產生復原碼", new { currentPassword = password, code = this.CodeNow(email), emailCode });

    [Given("^會員 \"([^\"]*)\" 要求寄出登入用的 Email 驗證碼$")]
    [When("^會員 \"([^\"]*)\" 要求寄出登入用的 Email 驗證碼$")]
    public Task When要求寄出登入驗證碼(string email) => this.PostJsonAsync("/api/v1/auth/login/two-factor/email-otp", new { challengeToken = this._challengeByEmail[email] }, null, null);

    [When("^使用者以票證 \"([^\"]*)\" 要求寄出登入用的 Email 驗證碼$")]
    public Task When以指定票證要求寄碼(string token) => this.PostJsonAsync("/api/v1/auth/login/two-factor/email-otp", new { challengeToken = token }, null, null);

    [Given("^會員 \"([^\"]*)\" 以票證與最近寄到的 Email 驗證碼完成登入$")]
    [When("^會員 \"([^\"]*)\" 以票證與最近寄到的 Email 驗證碼完成登入$")]
    public async Task When以最近Email驗證碼登入(string email) =>
        await this.CompleteLoginAsync(this._challengeByEmail[email], null, null, null, null, await this.RecentEmailCodeAsync(email));

    [When("^會員 \"([^\"]*)\" 以票證與舊的 Email 驗證碼完成登入$")]
    public Task When以舊Email驗證碼登入(string email) =>
        this.CompleteLoginAsync(this._challengeByEmail[email], null, null, null, null, this._oldEmailCodeByEmail[email]);

    [When("^會員 \"([^\"]*)\" 以票證與 Email 驗證碼 \"([^\"]*)\" 完成登入$")]
    public Task When以指定Email驗證碼登入(string email, string code) =>
        this.CompleteLoginAsync(this._challengeByEmail[email], null, null, null, null, code);

    [Given("^會員 \"([^\"]*)\" 以最新票證連續 (\\d+) 次輸入錯誤 Email 驗證碼$")]
    public async Task Given連續錯誤Email驗證碼(string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.CompleteLoginAsync(this._challengeByEmail[email], null, null, null, null, "000000");
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [Then("^回應的復原碼應為空$")]
    public void Then復原碼為空() => Assert.Empty(this.ReadRecoveryCodes());

    [Then("^會員 \"([^\"]*)\" 的二階段驗證狀態應為 Authenticator \"(已綁定|未綁定)\"、Email 驗證碼 \"(已綁定|未綁定)\"、只綁 Email 驗證碼 \"(是|否)\"、剩餘 (\\d+) 組復原碼$")]
    public async Task Then狀態(string email, string totp, string emailOtp, string only, int remaining)
    {
        var root = await this.GetStatusAsync(email);
        Assert.Equal(totp == "已綁定", root.GetProperty("totpEnabled").GetBoolean());
        Assert.Equal(emailOtp == "已綁定", root.GetProperty("emailOtpEnabled").GetBoolean());
        Assert.Equal(only == "是", root.GetProperty("emailOtpOnly").GetBoolean());
        Assert.Equal(totp == "已綁定" || emailOtp == "已綁定", root.GetProperty("enabled").GetBoolean());
        Assert.Equal(remaining, root.GetProperty("recoveryCodesRemaining").GetInt32());
    }

    [Then("^回應的可用方式應為 \"([^\"]*)\"，預設方式為 \"([^\"]*)\"$")]
    public void Then可用方式(string methods, string defaultMethod)
    {
        var root = JsonDocument.Parse(this._lastRawBody).RootElement;
        Assert.Equal(methods.Split(','), root.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToArray());
        Assert.Equal(defaultMethod, root.GetProperty("defaultMethod").GetString());
    }

    [Then("^信中應有 6 碼驗證碼$")]
    public void Then信中有驗證碼() => Assert.Matches(@"(?<!\d)\d{6}(?!\d)", this._lastMailBody);

    [Then("^資料庫中該會員的 Email 驗證碼只存雜湊$")]
    public async Task Then驗證碼只存雜湊()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var email = this._cookieByEmail.Keys.Single();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        var hash = (await db.EmailOtps.AsNoTracking().SingleAsync(o => o.MemberId == memberId)).CodeHash;
        var code = await this.RecentEmailCodeAsync(email);
        Assert.Matches("^[0-9A-Fa-f]{64}$", hash);
        Assert.NotEqual(code, hash);
        // 不是沒加鹽的 SHA256(code)：加鹽（會員 ID）才不會被彩虹表直接反查 6 位數字。
        Assert.NotEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code))), hash.ToUpperInvariant());
    }

    [Then("^回應的 Retry-After 應為 (\\d+)$")]
    public void ThenRetryAfter值(int seconds) =>
        Assert.Equal(seconds.ToString(), testBase.LastResponse!.Headers.GetValues("Retry-After").Single());

    [Then("^資料庫中該會員應有 (\\d+) 筆復原碼$")]
    public async Task Then復原碼筆數(int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(this._cookieByEmail.Keys.Single()))).Id;
        Assert.Equal(count, await db.RecoveryCodes.CountAsync(c => c.MemberId == memberId));
    }

    [Given("^會員 \"([^\"]*)\" 記下目前的復原碼為舊復原碼$")]
    public void Given記下舊復原碼(string email) => this._oldRecoveryByEmail[email] = this._recoveryByEmail[email];

    [Then("^新的復原碼與舊復原碼沒有任何重複$")]
    public void Then新舊復原碼不重複() => Assert.Empty(this._lastRecoveryCodes.Intersect(this._oldRecoveryByEmail.Values.Single()));

    private (HttpStatusCode Enable, HttpStatusCode Confirm, string ConfirmBody) _enableConfirmRace;

    // #176：固定交錯順序。先鎖住變更權杖列，讓綁定停在作廢權杖（交易未提交），此時送出的確認仍讀得到有效權杖；
    // 放鎖後綁定先提交，確認才寫入。不假設修法：確認改成先鎖會員列時，一樣是被綁定擋住。
    [When("^鎖住會員 \"([^\"]*)\" 的變更權杖列後依序送出 Email 驗證碼綁定與確認 Email 變更並放鎖$")]
    public async Task When綁定與確認並行(string email)
    {
        var code = await this.RecentEmailCodeAsync(email);
        string connectionString;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            connectionString = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.GetConnectionString()!;
        }

        await using var lockConn = new NpgsqlConnection(connectionString);
        await lockConn.OpenAsync();
        await using var pollConn = new NpgsqlConnection(connectionString);
        await pollConn.OpenAsync();
        // 斷言失敗時交易隨 dispose 回滾，背景請求自行結束。
        await using var lockTx = await lockConn.BeginTransactionAsync();
        await using (var lockCmd = new NpgsqlCommand(
            "SELECT 1 FROM verification_tokens WHERE token_hash = @hash AND used_at IS NULL FOR UPDATE", lockConn, lockTx))
        {
            lockCmd.Parameters.AddWithValue("hash", VerificationTokenHasher.Hash(this._tokenByMember[email]));
            Assert.NotNull(await lockCmd.ExecuteScalarAsync());
        }

        using var enableRequest = new HttpRequestMessage(HttpMethod.Post, $"{TwoFactorBase}/email-otp/enable") { Content = JsonContent.Create(new { code }) };
        enableRequest.Headers.Add("Cookie", this._cookieByEmail[email]);
        var enableTask = testBase.Client.SendAsync(enableRequest);
        var enablePid = await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(pollConn, lockConn.ProcessID, enableTask, "綁定請求未進入資料庫列鎖等待");

        var confirmTask = testBase.Client.PostAsJsonAsync("/api/v1/auth/confirm-email-change", new { verificationToken = this._tokenByMember[email] });
        await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(pollConn, enablePid, confirmTask, "確認請求未進入資料庫列鎖等待");

        await lockTx.CommitAsync();

        using var enableResponse = await enableTask;
        using var confirmResponse = await confirmTask;
        this._enableConfirmRace = (enableResponse.StatusCode, confirmResponse.StatusCode, await confirmResponse.Content.ReadAsStringAsync());
    }

    [Then("^並行的綁定應回應 200，確認 Email 變更應回應 410 權杖失效$")]
    public void Then並行綁定與確認結果()
    {
        Assert.Equal(HttpStatusCode.OK, this._enableConfirmRace.Enable);
        Assert.Equal(HttpStatusCode.Gone, this._enableConfirmRace.Confirm);
        Assert.Contains("https://auth.1111.com.tw/errors/verification-token-expired", this._enableConfirmRace.ConfirmBody);
    }

    // ---- 內部 ----

    private Task EnableEmailOtpAsync(string email, string code) => this.EnableEmailOtpCoreAsync(email, code);

    private async Task EnableEmailOtpCoreAsync(string email, string code)
    {
        await this.PostJsonAsync($"{TwoFactorBase}/email-otp/enable", new { code }, this._cookieByEmail[email], null);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.OK)
        {
            var codes = this.ReadRecoveryCodes();
            if (codes.Count > 0)
            {
                this._lastRecoveryCodes = codes;
                this._recoveryByEmail[email] = codes;
            }
        }
    }

    private async Task ManageAsync(string email, string action, object body)
    {
        var path = action switch
        {
            "解除 Email 驗證碼" => $"{TwoFactorBase}/email-otp/disable",
            "關閉 Authenticator" => $"{TwoFactorBase}/disable",
            _ => $"{TwoFactorBase}/recovery-codes",
        };
        await this.PostJsonAsync(path, body, this._cookieByEmail[email], null);
        if (action == "重新產生復原碼" && testBase.LastResponse!.StatusCode == HttpStatusCode.OK)
        {
            this._lastRecoveryCodes = this.ReadRecoveryCodes();
            this._recoveryByEmail[email] = this._lastRecoveryCodes;
        }
    }

    private async Task<string> RecentEmailCodeAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var to = this.A(email);
        var body = (await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == to && message.Subject == EmailOtpSubject)
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync()).Body;
        return Regex.Match(body, @"(?<!\d)\d{6}(?!\d)").Value;
    }
}
