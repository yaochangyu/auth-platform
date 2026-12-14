using System.Net.Http.Json;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 信任此裝置步驟。
public partial class IdentityEditSteps
{
    private readonly Dictionary<string, string> _trustedCookieByEmail = new();

    [Given("^會員 \"([^\"]*)\" 以票證與目前的驗證碼並勾選信任此裝置完成登入$")]
    [When("^會員 \"([^\"]*)\" 以票證與目前的驗證碼並勾選信任此裝置完成登入$")]
    public Task When勾選信任(string email) => this.CompleteTrustedAsync(email, this.CodeNow(email));

    [When("^會員 \"([^\"]*)\" 以票證與驗證碼 \"([^\"]*)\" 並勾選信任此裝置完成登入$")]
    public Task When指定碼勾選信任(string email, string code) => this.CompleteTrustedAsync(email, code);

    [Given("^會員 \"([^\"]*)\" 帶著信任裝置 Cookie 以密碼 \"([^\"]*)\" 登入第一步$")]
    [When("^會員 \"([^\"]*)\" 帶著信任裝置 Cookie 以密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When帶信任Cookie登入(string email, string password) =>
        this.LoginFirstStepAsync(email, this.A(email), password, null, null, this._trustedCookieByEmail[email]);

    [When("^會員 \"([^\"]*)\" 帶著信任裝置 Cookie 以密碼 \"([^\"]*)\" 並帶回跳目標 \"([^\"]*)\" 登入第一步$")]
    public Task When帶信任Cookie與回跳登入(string email, string password, string returnUrl) =>
        this.LoginFirstStepAsync(email, this.A(email), password, returnUrl, null, this._trustedCookieByEmail[email]);

    [When("^會員 \"([^\"]*)\" 帶著會員 \"([^\"]*)\" 的信任裝置 Cookie 以密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When帶別人的信任Cookie登入(string email, string owner, string password) =>
        this.LoginFirstStepAsync(email, this.A(email), password, null, null, this._trustedCookieByEmail[owner]);

    [When("^會員 \"([^\"]*)\" 帶著偽造的信任裝置 Cookie 以密碼 \"([^\"]*)\" 登入第一步$")]
    public Task When帶偽造Cookie登入(string email, string password) =>
        this.LoginFirstStepAsync(email, this.A(email), password, null, null, "trusted_device=" + new string('A', 64));

    [When("^會員 \"([^\"]*)\" 改密碼為 \"([^\"]*)\"$")]
    public Task When改密碼(string email, string newPassword) =>
        this.PostJsonAsync("/api/v1/member/password", new { currentPassword = "P@ssw0rd2026!", newPassword, confirmPassword = newPassword }, this._cookieByEmail[email], null, HttpMethod.Put);

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登出所有裝置$")]
    public Task When登出所有裝置(string email, string password) =>
        this.PostJsonAsync("/api/v1/member/sessions/logout-all", new { currentPassword = password }, this._cookieByEmail[email], null);

    [When("^會員 \"([^\"]*)\" 以密碼重設流程將密碼改為 \"([^\"]*)\"$")]
    public async Task When重設密碼(string email, string newPassword)
    {
        const string rawToken = "trusted-device-reset-token";
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var member = await db.Members.SingleAsync(candidate => candidate.Email == this.A(email));
            db.VerificationTokens.Add(new IdentityApi.Entities.VerificationToken
            {
                Id = Guid.NewGuid(), MemberId = member.Id, TokenHash = IdentityApi.Security.VerificationTokenHasher.Hash(rawToken),
                Purpose = IdentityApi.Entities.VerificationTokenPurpose.PasswordReset,
                ExpiresAt = testBase.TimeProvider.GetUtcNow().AddMinutes(15), CreatedAt = testBase.TimeProvider.GetUtcNow(),
            });
            await db.SaveChangesAsync();
        }

        await this.PostJsonAsync("/api/v1/auth/reset-password", new { verificationToken = rawToken, newPassword, confirmPassword = newPassword }, null, null);
        Assert.Equal(System.Net.HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Then("^回應應發放信任裝置 Cookie，HttpOnly、SameSite=Lax、路徑 \"([^\"]*)\"、效期 30 天$")]
    public void Then信任Cookie屬性(string path)
    {
        var header = this._lastTrustedSetCookie;
        Assert.NotNull(header);
        Assert.Matches("^trusted_device=[0-9A-F]{64};", header);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"path={path}", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", header, StringComparison.OrdinalIgnoreCase);
        var expires = DateTimeOffset.Parse(System.Text.RegularExpressions.Regex.Match(header, "expires=([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value);
        Assert.Equal(testBase.TimeProvider.GetUtcNow().AddDays(30), expires, TimeSpan.FromSeconds(2));
    }

    [Then("^回應不應發放信任裝置 Cookie$")]
    public void Then沒有信任Cookie() => Assert.Null(this._lastTrustedSetCookie);

    [Given("^資料庫中會員 \"([^\"]*)\" 應有 (\\d+) 筆信任裝置記錄，且只存雜湊$")]
    [Then("^資料庫中會員 \"([^\"]*)\" 應有 (\\d+) 筆信任裝置記錄，且只存雜湊$")]
    public async Task Then信任記錄(string email, int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(m => m.Email == this.A(email))).Id;
        var records = await db.TrustedDevices.AsNoTracking().Where(device => device.MemberId == memberId).ToListAsync();
        Assert.Equal(count, records.Count);
        foreach (var record in records)
        {
            Assert.Matches("^[0-9A-Fa-f]{64}$", record.TokenHash);
            Assert.All(this._trustedCookieByEmail.Values, cookie => Assert.NotEqual(cookie["trusted_device=".Length..], record.TokenHash, StringComparer.OrdinalIgnoreCase));
            Assert.Equal(record.CreatedAt.AddDays(30), record.ExpiresAt);
        }
    }

    private async Task CompleteTrustedAsync(string email, string code)
    {
        await this.CompleteLoginAsync(this._challengeByEmail[email], code, null, null, null, null, trustDevice: true);
        if (this._lastTrustedSetCookie is not null)
        {
            this._trustedCookieByEmail[email] = this._lastTrustedSetCookie.Split(';')[0];
        }
    }
}
