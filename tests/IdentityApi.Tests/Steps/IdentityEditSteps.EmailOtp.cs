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

    private (string Operation, HttpStatusCode OpStatus, HttpStatusCode ConfirmStatus, string OpBody, string ConfirmBody) _emailChangeRace;

    // #176：固定「操作先」交錯順序：先鎖變更權杖列讓操作停在提交前，再送確認使其讀到有效權杖後排隊；放鎖後操作先提交。
    [When("^鎖住會員 \"([^\"]*)\" 的變更權杖列後依序送出\"([^\"]*)\"與確認 Email 變更並放鎖$")]
    public Task When操作先與確認並行(string email, string operation) =>
        this.RunEmailChangeRaceAsync(email, operation, confirmFirst: false);

    // #176：固定「確認先」交錯順序：先鎖會員列讓確認等待，再送操作並等到入鎖或提前完成後放鎖。
    [When("^鎖住會員 \"([^\"]*)\" 的會員列後依序送出確認 Email 變更與\"([^\"]*)\"並放鎖$")]
    public Task When確認先與操作並行(string email, string operation) =>
        this.RunEmailChangeRaceAsync(email, operation, confirmFirst: true);

    [Then("^並行的\"([^\"]*)\"應回應 (\\d+)，確認 Email 變更應回應 (\\d+)$")]
    public void Then並行操作與確認結果(string operation, int expectedOpStatus, int expectedConfirmStatus)
    {
        Assert.Equal(operation, this._emailChangeRace.Operation);
        Assert.Equal((HttpStatusCode)expectedOpStatus, this._emailChangeRace.OpStatus);
        Assert.Equal((HttpStatusCode)expectedConfirmStatus, this._emailChangeRace.ConfirmStatus);
        if (expectedConfirmStatus == 410)
        {
            Assert.Contains("https://auth.1111.com.tw/errors/verification-token-expired", this._emailChangeRace.ConfirmBody);
        }

        if (expectedOpStatus == 400 && operation == "綁定 Email 驗證碼")
        {
            Assert.Contains("https://auth.1111.com.tw/errors/invalid-two-factor-code", this._emailChangeRace.OpBody);
        }
    }

    private async Task RunEmailChangeRaceAsync(string email, string operation, bool confirmFirst)
    {
        var sendOp = await this.PrepareRaceOperationAsync(email, operation);
        Func<Task<HttpResponseMessage>> sendConfirm = () =>
            testBase.Client.PostAsJsonAsync("/api/v1/auth/confirm-email-change", new { verificationToken = this._tokenByMember[email] });

        string connectionString;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            connectionString = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.GetConnectionString()!;
        }

        await using var lockConn = new NpgsqlConnection(connectionString);
        await lockConn.OpenAsync();
        await using var pollConn = new NpgsqlConnection(connectionString);
        await pollConn.OpenAsync();
        await using var lockTx = await lockConn.BeginTransactionAsync();

        if (confirmFirst)
        {
            await using var lockCmd = new NpgsqlCommand("SELECT 1 FROM members WHERE lower(email) = lower(@email) FOR UPDATE", lockConn, lockTx);
            lockCmd.Parameters.AddWithValue("email", this.A(email));
            Assert.NotNull(await lockCmd.ExecuteScalarAsync());
        }
        else
        {
            await using var lockCmd = new NpgsqlCommand(
                "SELECT 1 FROM verification_tokens WHERE token_hash = @hash AND used_at IS NULL FOR UPDATE", lockConn, lockTx);
            lockCmd.Parameters.AddWithValue("hash", VerificationTokenHasher.Hash(this._tokenByMember[email]));
            Assert.NotNull(await lockCmd.ExecuteScalarAsync());
        }

        Task<HttpResponseMessage>? firstTask = null;
        Task<HttpResponseMessage>? secondTask = null;
        try
        {
            if (confirmFirst)
            {
                firstTask = sendConfirm();
                var confirmPid = await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(
                    pollConn, lockConn.ProcessID, firstTask, "確認請求未進入資料庫列鎖等待");
                secondTask = sendOp();
                await WaitForSecondBlockedOrDoneAsync(
                    pollConn, lockConn.ProcessID, confirmPid, secondTask, "操作請求未進入資料庫列鎖等待或完成");
            }
            else
            {
                firstTask = sendOp();
                var opPid = await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(
                    pollConn, lockConn.ProcessID, firstTask, "操作請求未進入資料庫列鎖等待");
                secondTask = sendConfirm();
                await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(
                    pollConn, opPid, secondTask, "確認請求未進入資料庫列鎖等待");
            }

            await lockTx.CommitAsync();
        }
        catch
        {
            try
            {
                await lockTx.RollbackAsync();
            }
            catch
            {
                // 放鎖失敗仍須嘗試回收背景請求，保留原始斷言例外。
            }

            if (firstTask is not null)
            {
                await ForgotPasswordEnumerationSteps.DrainResponseAsync(firstTask);
            }

            if (secondTask is not null)
            {
                await ForgotPasswordEnumerationSteps.DrainResponseAsync(secondTask);
            }

            throw;
        }

        using var opResponse = await (confirmFirst ? secondTask : firstTask);
        using var confirmResponse = await (confirmFirst ? firstTask : secondTask);
        this._emailChangeRace = (
            operation,
            opResponse.StatusCode,
            confirmResponse.StatusCode,
            await opResponse.Content.ReadAsStringAsync(),
            await confirmResponse.Content.ReadAsStringAsync());
    }

    private async Task<Func<Task<HttpResponseMessage>>> PrepareRaceOperationAsync(string email, string operation)
    {
        var cookie = this._cookieByEmail[email];
        switch (operation)
        {
            case "綁定 Email 驗證碼":
            {
                var code = await this.RecentEmailCodeAsync(email);
                return () => this.SendPostWithCookieAsync($"{TwoFactorBase}/email-otp/enable", new { code }, cookie);
            }
            case "啟用 Authenticator":
            {
                var code = this.CodeNow(email);
                return () => this.SendPostWithCookieAsync($"{TwoFactorBase}/totp/enable", new { code }, cookie);
            }
            case "登出所有裝置":
                // shortcut: 競態測試情境皆使用標準密碼 P@ssw0rd2026!，若未來有異再參數化。
                return () => this.SendPostWithCookieAsync("/api/v1/member/sessions/logout-all", new { currentPassword = "P@ssw0rd2026!" }, cookie);
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    private async Task<HttpResponseMessage> SendPostWithCookieAsync(string path, object payload, string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        req.Headers.Add("Cookie", cookie);
        return await testBase.Client.SendAsync(req);
    }

    private static async Task WaitForSecondBlockedOrDoneAsync(
        NpgsqlConnection pollConn,
        int lockPid,
        int confirmPid,
        Task<HttpResponseMessage> opTask,
        string failMessage)
    {
        await using var waitCmd = new NpgsqlCommand(
            """
            SELECT pid FROM pg_stat_activity
            WHERE datname = current_database()
              AND pid <> @confirmPid
              AND (@lockPid = ANY(pg_blocking_pids(pid)) OR @confirmPid = ANY(pg_blocking_pids(pid)))
            LIMIT 1
            """,
            pollConn);
        waitCmd.Parameters.AddWithValue("lockPid", lockPid);
        waitCmd.Parameters.AddWithValue("confirmPid", confirmPid);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (opTask.IsCompleted)
            {
                return;
            }

            var blockedPid = await waitCmd.ExecuteScalarAsync();
            if (blockedPid is not null and not DBNull)
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail($"{failMessage}（lockPid={lockPid}, confirmPid={confirmPid}）");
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
