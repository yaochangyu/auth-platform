using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 設定密碼的跨會員與並行情境。
public partial class SocialLoginSteps
{
    private int[] _setStatuses = [];
    private string[] _setPasswords = [];

    [When("^以 Session \"([^\"]*)\" 以寄到 \"([^\"]*)\" 的最近設定密碼驗證碼與新密碼 \"([^\"]*)\" 設定密碼$")]
    public async Task When以他人的碼設定密碼(string session, string codeEmail, string password) =>
        await this.SetPasswordAsync(session, await this.LatestSetPasswordCodeAsync(codeEmail), password, password);

    [Then("^Email 為 \"([^\"]*)\" 的會員應沒有設定密碼$")]
    public async Task Then指定會員沒有密碼(string email) => Assert.Null((await this.FindMemberAsync(email)).PasswordHash);

    [Then("^資料庫不應保存設定密碼驗證碼的明碼$")]
    public async Task Then沒有明碼()
    {
        var code = await this.LatestSetPasswordCodeAsync(this._currentEmail);
        var member = await this.FindMemberAsync(this._currentEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tokens = await db.VerificationTokens.AsNoTracking()
            .Where(token => token.MemberId == member.Id && token.Purpose == VerificationTokenPurpose.SetPassword)
            .ToListAsync();
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.DoesNotContain(code, token.TokenHash));
    }

    [When("^以 Session \"([^\"]*)\" 以最近寄到的設定密碼驗證碼同時送出 (\\d+) 次設定密碼，新密碼各不相同$")]
    public async Task When同時設定(string session, int times)
    {
        var code = await this.LatestSetPasswordCodeAsync(this._currentEmail);
        this._setPasswords = [.. Enumerable.Range(0, times).Select(index => $"N3wP@ssw0rd2026!{index}")];
        var responses = await Task.WhenAll(this._setPasswords.Select(password => this.PostSetAsync(session, code, password)));
        this._setStatuses = [.. responses.Select(response => (int)response.StatusCode)];
        await testBase.RecordAsync(responses[0]);
    }

    [Then("^其中恰有 1 次回應 204，其餘回應 400 或 409$")]
    public void Then並行設定結果()
    {
        Assert.Equal(1, this._setStatuses.Count(status => status == 204));
        Assert.All(this._setStatuses.Where(status => status != 204), status => Assert.Contains(status, new[] { 400, 409 }));
    }

    [Then("^該會員的密碼應為回應 204 的那一個$")]
    public async Task Then密碼為成功的那一個()
    {
        var winner = this._setPasswords[Array.IndexOf(this._setStatuses, 204)];
        var member = await this.FindMemberAsync(this._currentEmail);
        Assert.Equal(PasswordVerificationResult.Success, new PasswordHasher<Member>().VerifyHashedPassword(member, member.PasswordHash!, winner));
    }

    [When("^以 Session \"([^\"]*)\" 同時送出 (\\d+) 次錯誤的驗證碼設定密碼$")]
    public async Task When同時送出錯誤碼(string session, int times)
    {
        var real = await this.LatestSetPasswordCodeAsync(this._currentEmail);
        var wrong = real == "000000" ? "111111" : "000000";
        var responses = await Task.WhenAll(Enumerable.Range(0, times).Select(_ => this.PostSetAsync(session, wrong, "N3wP@ssw0rd2026!")));
        Assert.All(responses, response => Assert.Contains((int)response.StatusCode, new[] { 400, 429 }));
    }

    private Task<HttpResponseMessage> PostSetAsync(string session, string code, string password)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/password/set")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { code, newPassword = password, confirmPassword = password }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Cookie", this._sessions[session]);
        return this.Client.SendAsync(request);
    }
}
