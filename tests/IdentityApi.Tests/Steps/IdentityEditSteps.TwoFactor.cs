using System.Net;
using Microsoft.AspNetCore.DataProtection;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 二階段驗證（TOTP）步驟，與其他身分編輯步驟共用 Email 別名與 Cookie。
public partial class IdentityEditSteps
{
    private const string TwoFactorBase = "/api/v1/member/two-factor";
    private readonly Dictionary<string, string> _secretByEmail = new();
    private readonly Dictionary<string, string> _oldSecretByEmail = new();
    private readonly Dictionary<string, List<string>> _recoveryByEmail = new();
    private readonly Dictionary<string, List<string>> _oldRecoveryByEmail = new();
    private readonly Dictionary<string, string> _otherCookieByEmail = new();
    private List<string> _lastRecoveryCodes = [];

    private string CodeNow(string email, int offsetSeconds = 0) =>
        TotpTestHelper.CodeAt(this._secretByEmail[email], testBase.TimeProvider.GetUtcNow().AddSeconds(offsetSeconds));

    [Given("^會員 \"([^\"]*)\" 在另一台裝置也登入並持有 Session Cookie$")]
    public async Task Given另一台裝置登入(string email)
    {
        using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new IdentityApi.Contracts.LoginRequest(this.A(email), "P@ssw0rd2026!", null));
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var values));
        this._otherCookieByEmail[email] = string.Join("; ", values).Split(';')[0].Trim();
    }

    [Then("^另一台裝置的 Session Cookie 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then另一台裝置(int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._otherCookieByEmail.Values.Single());
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Given("^會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 開始綁定 Authenticator$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 開始綁定 Authenticator$")]
    public async Task When開始綁定(string email, string password)
    {
        await this.PostJsonAsync($"{TwoFactorBase}/totp/setup", new { currentPassword = password }, this._cookieByEmail[email], null);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.OK)
        {
            this._secretByEmail[email] = JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("secret").GetString()!;
        }
    }

    [Given("^會員 \"([^\"]*)\" 記下目前的密鑰為舊密鑰$")]
    public void Given記下舊密鑰(string email) => this._oldSecretByEmail[email] = this._secretByEmail[email];

    [When("^會員 \"([^\"]*)\" 以舊密鑰輸入目前的驗證碼啟用$")]
    public Task When以舊密鑰啟用(string email) =>
        this.EnableAsync(email, TotpTestHelper.CodeAt(this._oldSecretByEmail[email], testBase.TimeProvider.GetUtcNow()));

    [When("^會員 \"([^\"]*)\" 輸入 Authenticator 目前的驗證碼啟用$")]
    public Task When輸入目前驗證碼啟用(string email) => this.EnableAsync(email, this.CodeNow(email));

    [When("^會員 \"([^\"]*)\" 輸入與現在相差 (-?\\d+) 秒的驗證碼啟用$")]
    public Task When輸入偏移驗證碼啟用(string email, int offset) => this.EnableAsync(email, this.CodeNow(email, offset));

    [When("^會員 \"([^\"]*)\" 輸入驗證碼 \"([^\"]*)\" 啟用$")]
    public Task When輸入驗證碼啟用(string email, string code) => this.EnableAsync(email, code);

    [Given("^會員 \"([^\"]*)\" 已啟用 Authenticator$")]
    public async Task Given已啟用(string email)
    {
        await this.Given已啟用維持區間(email);
        // 啟用已使用目前的時間區間；往後一個區間，之後才有「新的」驗證碼可用。
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(30));
    }

    [Given("^會員 \"([^\"]*)\" 已啟用 Authenticator 並維持在啟用當下的時間區間$")]
    public async Task Given已啟用維持區間(string email)
    {
        await this.When開始綁定(email, "P@ssw0rd2026!");
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
        await this.EnableAsync(email, this.CodeNow(email));
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與目前的驗證碼關閉二階段驗證$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與目前的驗證碼關閉二階段驗證$")]
    public Task When以目前驗證碼關閉(string email, string password) => this.DisableAsync(email, password, this.CodeNow(email), null);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與相差 (-?\\d+) 秒的驗證碼關閉二階段驗證$")]
    public Task When以偏移驗證碼關閉(string email, string password, int offset) => this.DisableAsync(email, password, this.CodeNow(email, offset), null);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 關閉二階段驗證$")]
    public Task When以指定驗證碼關閉(string email, string password, string code) => this.DisableAsync(email, password, code, null);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 連續 (\\d+) 次關閉二階段驗證$")]
    public async Task When連續關閉(string email, string password, string code, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.DisableAsync(email, password, code, null);
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與復原碼 \"([^\"]*)\" 關閉二階段驗證$")]
    public Task When以指定復原碼關閉(string email, string password, string recovery) => this.DisableAsync(email, password, null, recovery);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組復原碼關閉二階段驗證$")]
    public Task When以第幾組復原碼關閉(string email, string password, int index) =>
        this.DisableAsync(email, password, null, this._recoveryByEmail[email][index - 1]);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組舊復原碼關閉二階段驗證$")]
    public Task When以舊復原碼關閉(string email, string password, int index) =>
        this.DisableAsync(email, password, null, this._oldRecoveryByEmail[email][index - 1]);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組新復原碼關閉二階段驗證$")]
    public Task When以新復原碼關閉(string email, string password, int index) =>
        this.DisableAsync(email, password, null, this._recoveryByEmail[email][index - 1]);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 關閉二階段驗證，驗證碼為 \"([^\"]*)\"，復原碼為 \"([^\"]*)\"$")]
    public Task When以欄位組合關閉(string email, string password, string code, string recovery) =>
        this.DisableAsync(email, password, code.Length == 0 ? null : code, recovery.Length == 0 ? null : recovery);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與目前的驗證碼重新產生復原碼$")]
    public Task When以目前驗證碼重新產生(string email, string password) => this.RegenerateAsync(email, password, this.CodeNow(email), null);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 重新產生復原碼$")]
    public Task When以指定驗證碼重新產生(string email, string password, string code) => this.RegenerateAsync(email, password, code, null);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與第 (\\d+) 組復原碼重新產生復原碼$")]
    public Task When以復原碼重新產生(string email, string password, int index) =>
        this.RegenerateAsync(email, password, null, this._recoveryByEmail[email][index - 1]);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與(小寫|去掉連字號|前後有空白)的第 (\\d+) 組復原碼關閉二階段驗證$")]
    public Task When以變形復原碼關閉(string email, string password, string variant, int index)
    {
        var code = this._recoveryByEmail[email][index - 1];
        code = variant switch { "小寫" => code.ToLowerInvariant(), "去掉連字號" => code.Replace("-", string.Empty), _ => $"  {code} " };
        return this.DisableAsync(email, password, null, code);
    }

    [Given("^會員 \"([^\"]*)\" 連續 (\\d+) 次輸入驗證碼 \"([^\"]*)\" 啟用$")]
    public async Task Given連續啟用(string email, int times, string code)
    {
        for (var i = 0; i < times; i++)
        {
            await this.EnableAsync(email, code);
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 連續 5 次關閉二階段驗證但第 5 次預期被鎖定$")]
    public async Task Given連續關閉直到鎖定(string email, string password, string code)
    {
        for (var i = 0; i < 4; i++)
        {
            await this.DisableAsync(email, password, code, null);
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }

        await this.DisableAsync(email, password, code, null);
        Assert.Equal((HttpStatusCode)423, testBase.LastResponse!.StatusCode);
    }

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 呼叫 \"([A-Z]+) ([^\"]*)\"$")]
    public Task When呼叫端點(string email, string password, string method, string path) =>
        this.PostJsonAsync(path, new { currentPassword = password, code = "123456" }, this._cookieByEmail[email], null, new HttpMethod(method));

    [When("^匿名使用者呼叫 \"([A-Z]+) ([^\"]*)\"$")]
    public Task When匿名呼叫(string method, string path) =>
        this.PostJsonAsync(path, new { currentPassword = "P@ssw0rd2026!", code = "123456" }, null, null, new HttpMethod(method));

    [When("^會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 呼叫 \"([A-Z]+) ([^\"]*)\"$")]
    public async Task When以Bearer呼叫(string email, string scope, string method, string path) =>
        await this.PostJsonAsync(path, new { currentPassword = "P@ssw0rd2026!", code = "123456" }, null, await this.BearerAsync(email, scope), new HttpMethod(method));

    [Then("^回應應包含 Base32 密鑰與以 \"([^\"]*)\" 開頭的網址$")]
    public void Then含密鑰與網址(string prefix)
    {
        var root = JsonDocument.Parse(this._lastRawBody).RootElement;
        Assert.Matches("^[A-Z2-7]{16,}$", root.GetProperty("secret").GetString()!);
        Assert.StartsWith(prefix, root.GetProperty("otpauthUri").GetString());
    }

    [Then("^回應應包含 10 組格式正確且不重複的復原碼$")]
    public void Then十組復原碼()
    {
        var codes = this.ReadRecoveryCodes();
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, code => Assert.Matches("^[A-Z0-9]{5}-[A-Z0-9]{5}$", code));
        this._lastRecoveryCodes = codes;
    }

    [Then("^新的復原碼與啟用時取得的復原碼沒有任何重複$")]
    public void Then沒有重複()
    {
        var old = this._oldRecoveryByEmail.Values.Single();
        Assert.NotEmpty(old);
        Assert.Empty(this._lastRecoveryCodes.Intersect(old));
    }

    [Then("^會員 \"([^\"]*)\" 的二階段驗證狀態應為未啟用$")]
    public async Task Then狀態未啟用(string email)
    {
        var root = await this.GetStatusAsync(email);
        Assert.False(root.GetProperty("enabled").GetBoolean());
        Assert.False(root.GetProperty("totpEnabled").GetBoolean());
        Assert.Equal(0, root.GetProperty("recoveryCodesRemaining").GetInt32());
    }

    [Then("^會員 \"([^\"]*)\" 的二階段驗證狀態應為已啟用且剩餘 (\\d+) 組復原碼$")]
    public async Task Then狀態已啟用(string email, int remaining)
    {
        var root = await this.GetStatusAsync(email);
        Assert.True(root.GetProperty("enabled").GetBoolean());
        Assert.True(root.GetProperty("totpEnabled").GetBoolean());
        Assert.Equal(remaining, root.GetProperty("recoveryCodesRemaining").GetInt32());
    }

    [Then("^該信內容不應包含任何復原碼$")]
    public void Then信不含復原碼()
    {
        Assert.NotEmpty(this._lastMailBody);
        Assert.NotEmpty(this._lastRecoveryCodes);
        Assert.All(this._lastRecoveryCodes, code => Assert.DoesNotContain(code.Replace("-", string.Empty), this._lastMailBody.Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase));
    }

    [Then("^該信內容不應包含密鑰$")]
    public void Then信不含密鑰()
    {
        Assert.NotEmpty(this._lastMailBody);
        Assert.DoesNotContain(this._secretByEmail["tfa-user@example.com"], this._lastMailBody, StringComparison.OrdinalIgnoreCase);
    }

    [Then("^查詢二階段驗證狀態的回應不應包含密鑰$")]
    public async Task Then狀態不含密鑰()
    {
        var root = await this.GetStatusAsync("tfa-user@example.com");
        Assert.False(root.TryGetProperty("secret", out _));
        Assert.DoesNotContain(this._secretByEmail["tfa-user@example.com"], root.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Then("^資料庫中不應有該會員的二階段驗證資料$")]
    public async Task Then沒有二階段資料()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A("tfa-user@example.com"))).Id;
        Assert.False(await db.TwoFactorCredentials.AnyAsync(c => c.MemberId == memberId));
        Assert.False(await db.RecoveryCodes.AnyAsync(c => c.MemberId == memberId));
    }

    [Then("^資料庫中的 TOTP 密鑰應是以 Data Protection 加密過的，解密後等於設定時的密鑰$")]
    public async Task Then密鑰加密()
    {
        var email = "tfa-user@example.com";
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        var stored = (await db.TwoFactorCredentials.AsNoTracking().SingleAsync(c => c.MemberId == memberId)).ProtectedSecret;
        Assert.NotEqual(this._secretByEmail[email], stored);
        Assert.DoesNotContain(this._secretByEmail[email], stored, StringComparison.OrdinalIgnoreCase);

        // 目的字串是公開契約的一部分：改了就等於放棄既有密鑰，所以固定下來。
        var protector = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()
            .CreateProtector("IdentityApi.TwoFactor.TotpSecret.v1");
        Assert.Equal(this._secretByEmail[email], protector.Unprotect(stored));
    }

    [Then("^資料庫中應有該會員 (\\d+) 筆只存雜湊的復原碼$")]
    public async Task Then復原碼雜湊(int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A("tfa-user@example.com"))).Id;
        var hashes = await db.RecoveryCodes.AsNoTracking().Where(c => c.MemberId == memberId).Select(c => c.CodeHash).ToListAsync();
        Assert.Equal(count, hashes.Count);
        foreach (var code in this._lastRecoveryCodes)
        {
            var bare = code.Replace("-", string.Empty);
            Assert.DoesNotContain(code, hashes, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(bare, hashes, StringComparer.OrdinalIgnoreCase);
            Assert.All(hashes, hash => Assert.DoesNotContain(bare, hash, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Then("^會員 \"([^\"]*)\" 的失敗次數應為 (\\d+)$")]
    public async Task Then失敗次數(string email, int expected) => Assert.Equal(expected, (await this.MemberAsync(email)).FailedLoginAttempts);

    // ---- 內部 ----

    private async Task RegenerateAsync(string email, string password, string? code, string? recovery)
    {
        this._oldRecoveryByEmail[email] = this._recoveryByEmail.GetValueOrDefault(email) ?? [];
        await this.PostJsonAsync($"{TwoFactorBase}/recovery-codes", new { currentPassword = password, code, recoveryCode = recovery }, this._cookieByEmail[email], null);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.OK)
        {
            this._lastRecoveryCodes = this.ReadRecoveryCodes();
            this._recoveryByEmail[email] = this._lastRecoveryCodes;
        }
    }

    private async Task EnableAsync(string email, string code)
    {
        await this.PostJsonAsync($"{TwoFactorBase}/totp/enable", new { code }, this._cookieByEmail[email], null);
        if (testBase.LastResponse!.StatusCode == HttpStatusCode.OK)
        {
            this._lastRecoveryCodes = this.ReadRecoveryCodes();
            this._recoveryByEmail[email] = this._lastRecoveryCodes;
        }
    }

    private Task DisableAsync(string email, string password, string? code, string? recovery) =>
        this.PostJsonAsync($"{TwoFactorBase}/disable", new { currentPassword = password, code, recoveryCode = recovery }, this._cookieByEmail[email], null);

    private List<string> ReadRecoveryCodes() =>
        JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();

    private async Task<JsonElement> GetStatusAsync(string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, TwoFactorBase);
        request.Headers.Add("Cookie", this._cookieByEmail[email]);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private async Task PostJsonAsync(string path, object body, string? cookie, string? bearer, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (request.Method != HttpMethod.Get)
        {
            request.Content = JsonContent.Create(body);
        }

        await this.SendAsync(request, cookie, bearer);
    }
}
