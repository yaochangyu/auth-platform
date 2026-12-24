extern alias admin;

using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #113：稽核情境。獨立資料庫與稽核查詢沿用 FirstAdminSetupSteps。
public partial class PasswordPolicySteps
{
    private const string WrongPassword = "Wrong!aaaa1234";
    private string _change = string.Empty;
    private (string? Hash, string Stamp, int History, int Tokens) _before;

    private FirstAdminSetupSteps Setup => scenarioContext.ScenarioContainer.Resolve<FirstAdminSetupSteps>();

    private async Task<List<admin::AdminApi.Entities.AuditLog>> LogsAsync() =>
        [.. (await this.Setup.AuditLogsAsync()).OrderBy(log => log.Id)];

    private static string? Detail(admin::AdminApi.Entities.AuditLog log, string name) =>
        JsonDocument.Parse(log.DetailsJson!).RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;

    private async Task<admin::AdminApi.Entities.AuditLog> LatestAsync(string action)
    {
        var member = await this.MemberAsync();
        var log = (await this.LogsAsync()).Last(candidate => candidate.Action == action);
        Assert.Equal(member.Id, log.ActorMemberId);
        Assert.Equal("member", log.TargetType);
        Assert.Equal(member.Id.ToString(), log.TargetId);
        return log;
    }

    [Given("^稽核情境的會員 \"([^\"]*)\"$")]
    public Task Given稽核會員(string email) => this.CreateMemberAsync(email, P("P1"));

    [When("^稽核會員從 IP \"([^\"]*)\" 以錯誤密碼登入$")]
    public async Task When錯誤登入自(string ip) => await this.LoginAsync(WrongPassword, ip);

    [When("^稽核會員以正確密碼登入$")]
    public async Task When稽核正確登入() => await this.LoginAsync();

    [Given("^稽核會員連續 (\\d+) 次以錯誤密碼登入$")]
    public async Task Given連續錯誤(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await this.LoginAsync(WrongPassword);
        }
    }

    [Given("^稽核會員的狀態為 \"([^\"]*)\"$")]
    public Task Given狀態(string state) => state switch
    {
        "待驗證" => this.UpdateMemberAsync(member => member.Status = MemberStatus.Pending),
        "停權" => this.Given停權(),
        "密碼已到期" => this.BackdateAsync(181),
        _ => this.Given停用(),
    };

    [Then("^稽核會員應有 1 筆登入失敗稽核，原因 \"([^\"]*)\"、方式 \"([^\"]*)\"、IP \"([^\"]*)\"$")]
    public async Task Then登入失敗稽核(string reason, string method, string ip)
    {
        var log = await this.LatestAsync("member.login_failed");
        Assert.Single(await this.LogsAsync());
        Assert.Equal(reason, Detail(log, "reason"));
        Assert.Equal(method, Detail(log, "method"));
        Assert.Equal(ip, log.ClientIp);
    }

    [Then("^稽核會員最新的登入失敗稽核原因應為 \"([^\"]*)\"$")]
    public async Task Then原因(string reason) => Assert.Equal(reason, Detail(await this.LatestAsync("member.login_failed"), "reason"));

    [Then("^稽核會員最新稽核的方式應為 \"([^\"]*)\"$")]
    public async Task Then方式(string method) => Assert.Equal(method, Detail(await this.LatestAsync("member.login_failed"), "method"));

    [Then("^稽核紀錄總筆數應為 (\\d+)$")]
    public async Task Then總筆數(int count) => Assert.Equal(count, (await this.LogsAsync()).Count);

    [Given("^稽核會員已啟用 Authenticator$")]
    public Task Given稽核Totp() => this.EnableTotpAsync();

    [Given("^稽核會員已啟用 Authenticator 並已登入$")]
    public async Task Given稽核Totp登入()
    {
        await this.LoginSuccessfullyAsync();
        await this.EnableTotpAsync();
    }

    [When("^稽核會員通過密碼後提交錯誤的第二因子$")]
    public async Task When錯誤第二因子()
    {
        await this.PassPasswordStepAsync();
        await this.SecondFactorAsync(this.TotpCode(10), trustDevice: false);
    }

    [When("^稽核會員執行 \"([^\"]*)\" 並提交錯誤的(目前密碼|第二因子)$")]
    public async Task When敏感操作失敗(string operation, string credential)
    {
        var password = credential == "目前密碼" ? WrongPassword : this._password;
        switch (operation)
        {
            case "改密碼":
                await this.ChangePasswordAsync(password, this.NewPassword());
                break;
            case "變更 Email":
                await this.SendAsync(HttpMethod.Post, "/api/v1/member/email-change", new { newEmail = "other@example.com", currentPassword = password, code = this.TotpCode() }, this._sessionCookie);
                break;
            default:
                await this.SendAsync(HttpMethod.Post, "/api/v1/member/two-factor/disable", new { currentPassword = password, code = this.TotpCode(10) }, this._sessionCookie);
                break;
        }
    }

    [When("^以不存在的帳號登入$")]
    public async Task When不存在帳號() =>
        await this.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email = "audit-nobody@example.com", password = WrongPassword });

    private async Task PrepareAsync(string change)
    {
        this._change = change;
        switch (change)
        {
            case "改密碼":
                await this.LoginSuccessfullyAsync();
                break;
            case "重設密碼":
                await this.IssueResetTokenAsync();
                break;
            case "首次設定密碼":
                await this.LoginSuccessfullyAsync();
                await this.UpdateMemberAsync(member =>
                {
                    member.PasswordHash = null;
                    member.PasswordChangedAt = null;
                    member.EmailVerifiedAt = testBase.TimeProvider.GetUtcNow();
                });
                await this.SendSetCodeAsync();
                break;
            default:
                await this.BackdateAsync(181);
                await this.LoginAsync();
                this._changeToken = await this.ReadChangeTokenAsync();
                break;
        }
    }

    private Task<HttpResponseMessage> SubmitAsync() => this._change switch
    {
        "改密碼" => this.ChangePasswordAsync(this._password, this.NewPassword()),
        "重設密碼" => this.ResetAsync(this.NewPassword()),
        "首次設定密碼" => this.SetPasswordWithCodeAsync(this.NewPassword()),
        _ => this.ChangeExpiredAsync(this.NewPassword()),
    };

    [When("^稽核會員完成 \"([^\"]*)\"$")]
    public async Task When完成異動(string change)
    {
        await this.PrepareAsync(change);
        await this.SubmitAsync();
    }

    [Then("^稽核會員應有 1 筆 \"([^\"]*)\" 稽核$")]
    public async Task Then事件(string action)
    {
        await this.LatestAsync(action);
        Assert.Single(await this.LogsAsync(), log => log.Action == action);
    }

    [Then("^稽核會員 \"([^\"]*)\" 稽核的 trigger 應為 \"([^\"]*)\"$")]
    public async Task ThenTrigger(string action, string trigger) => Assert.Equal(trigger, Detail(await this.LatestAsync(action), "trigger"));

    [Given("^稽核會員依序經歷登入失敗、到期強制變更、改密碼、重設密碼、首次設定密碼$")]
    public async Task Given全部經歷()
    {
        await this.LoginAsync(WrongPassword);
        foreach (var change in new[] { "到期強制變更", "改密碼", "重設密碼", "首次設定密碼" })
        {
            testBase.TimeProvider.Advance(TimeSpan.FromMinutes(2));
            await this.PrepareAsync(change);
            this._secrets.Add((await this.MemberAsync()).PasswordHash ?? this._password);
            Assert.True((await this.SubmitAsync()).IsSuccessStatusCode, change);
        }
    }

    [Then("^稽核紀錄不應包含任何用過的密碼、密碼雜湊、權杖、驗證碼或 Email$")]
    public async Task Then無秘密()
    {
        var logs = await this.LogsAsync();
        // 登入失敗、到期登入（password-expired）與四次密碼異動。
        Assert.Equal(6, logs.Count);
        var text = string.Join('\n', logs.Select(log => $"{log.BeforeJson} {log.AfterJson} {log.DetailsJson}"));
        Assert.All(this._secrets.Append(this._email).Append((await this.MemberAsync()).PasswordHash!), secret => Assert.DoesNotContain(secret, text));
    }

    private async Task<(string? Hash, string Stamp, int History, int Tokens)> SnapshotAsync()
    {
        var member = await this.MemberAsync();
        var history = await this.DbAsync(db => db.PasswordHistories.CountAsync(entry => entry.MemberId == member.Id));
        using var scope = testBase.Factory.Services.CreateScope();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var valid = 0;
        await foreach (var token in tokens.FindBySubjectAsync(member.Id.ToString()))
        {
            valid += await tokens.HasStatusAsync(token, OpenIddictConstants.Statuses.Valid) ? 1 : 0;
        }

        return (member.PasswordHash, member.SecurityStamp, history, valid);
    }

    [Given("^稽核會員已準備好 \"([^\"]*)\" 並授權過第三方應用程式$")]
    public async Task Given準備異動(string change)
    {
        await this.PrepareAsync(change);
        var member = await this.MemberAsync();
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().CreateAsync(new OpenIddictTokenDescriptor
            {
                Subject = member.Id.ToString(),
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.TokenTypeHints.RefreshToken,
            });
        }

        this._before = await this.SnapshotAsync();
        Assert.Equal(1, this._before.Tokens);
    }

    [When("^稽核會員送出該異動$")]
    public async Task When送出() => await this.SubmitAsync();

    [Then("^稽核會員的密碼、安全戳記、密碼歷史與第三方 Token 應未改變$")]
    public async Task Then未改變() => Assert.Equal(this._before, await this.SnapshotAsync());

    [Then("^該異動使用的憑據應仍未使用$")]
    public async Task Then憑據未用()
    {
        var member = await this.MemberAsync();
        Assert.False(await this.DbAsync(db => db.VerificationTokens.AnyAsync(token => token.MemberId == member.Id && token.UsedAt != null)));
    }
}
