using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #130：撤銷失敗整筆回復。沿用 #113 的密碼異動步驟與獨立資料庫。
public partial class PasswordPolicySteps
{
    private const string LogoutAll = "登出所有裝置";
    private string _snapshot = string.Empty;
    private string _faultTable = string.Empty;
    private IServiceScope? _revokeScope;

    [Given("^撤銷情境的會員 \"([^\"]*)\"$")]
    public Task Given撤銷情境會員(string email) => this.CreateMemberAsync(email, P("P1"));

    [Given("^該會員已準備好 \"([^\"]*)\"，且有多個 Session、信任裝置、待確認的 Email 變更與第三方授權$")]
    public async Task Given準備撤銷異動(string change)
    {
        // 另一台裝置的 Session。
        await this.LoginSuccessfullyAsync();
        if (change == LogoutAll)
        {
            this._change = change;
            await this.LoginSuccessfullyAsync();
        }
        else
        {
            await this.PrepareAsync(change);
        }

        var member = await this.MemberAsync();
        var now = testBase.TimeProvider.GetUtcNow();
        await this.DbAsync(async db =>
        {
            db.TrustedDevices.Add(new TrustedDevice { Id = Guid.NewGuid(), MemberId = member.Id, TokenHash = Guid.NewGuid().ToString("N"), CreatedAt = now, ExpiresAt = now.AddDays(30) });
            db.VerificationTokens.Add(new VerificationToken { Id = Guid.NewGuid(), MemberId = member.Id, TokenHash = Guid.NewGuid().ToString("N"), Purpose = VerificationTokenPurpose.EmailChange, Payload = "new@example.com", CreatedAt = now, ExpiresAt = now.AddMinutes(30) });
            await db.SaveChangesAsync();
        });

        using var scope = testBase.Factory.Services.CreateScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var authorization = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            Subject = member.Id.ToString(),
            Status = OpenIddictConstants.Statuses.Valid,
            Type = OpenIddictConstants.AuthorizationTypes.Permanent,
        });
        await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().CreateAsync(new OpenIddictTokenDescriptor
        {
            AuthorizationId = await authorizations.GetIdAsync(authorization),
            Subject = member.Id.ToString(),
            Status = OpenIddictConstants.Statuses.Valid,
            Type = OpenIddictConstants.TokenTypeHints.RefreshToken,
        });

        this._snapshot = await this.MemberStateAsync();
    }

    [Given("^撤銷第三方(Token|授權)時資料庫會失敗$")]
    public Task Given撤銷故障(string target)
    {
        this._faultTable = target == "Token" ? "openiddict_tokens" : "openiddict_authorizations";
        return FirstAdminSetupSteps.ExecuteAsync(this.Setup.ConnectionString, $"""
            create function reject_revoke() returns trigger language plpgsql as $$ begin raise exception 'revoke rejected'; end $$;
            create trigger reject_revoke before update on {this._faultTable} for each row execute function reject_revoke();
            """);
    }

    // 延後到 COMMIT 才觸發的 constraint trigger。
    [Given("^撤銷完成後提交時資料庫會失敗$")]
    public Task Given提交故障() => FirstAdminSetupSteps.ExecuteAsync(this.Setup.ConnectionString, """
        create function reject_commit() returns trigger language plpgsql as $$ begin raise exception 'commit rejected'; end $$;
        create constraint trigger reject_commit after update on sessions deferrable initially deferred for each row execute function reject_commit();
        """);

    [When("^在同一範圍內撤銷該會員的 Token 後(提交|回復)交易$")]
    public async Task When同範圍撤銷(string ending)
    {
        var member = await this.MemberAsync();
        this._revokeScope = testBase.Factory.Services.CreateScope();
        var services = this._revokeScope.ServiceProvider;
        await using var transaction = await services.GetRequiredService<IdentityApiDbContext>().Database.BeginTransactionAsync();
        await services.GetRequiredService<IConnectedAppRepository>().RevokeAllTokensAsync(member.Id, CancellationToken.None);
        await (ending == "提交" ? transaction.CommitAsync() : transaction.RollbackAsync());
    }

    [Then("^該範圍的授權伺服器資料庫仍可查詢$")]
    public async Task Then仍可查詢()
    {
        using var scope = this._revokeScope!;
        Assert.True(await scope.ServiceProvider.GetRequiredService<AuthServerDbContext>().Database.CanConnectAsync());
        await scope.ServiceProvider.GetRequiredService<AuthServerDbContext>().Database.ExecuteSqlRawAsync("select 1");
    }

    [When("^該會員送出撤銷情境的異動$")]
    public async Task When送出撤銷異動()
    {
        if (this._change == LogoutAll)
        {
            await this.SendAsync(HttpMethod.Post, "/api/v1/member/sessions/logout-all", new { currentPassword = this._password }, this._sessionCookie);
        }
        else
        {
            await this.SubmitAsync();
        }
    }

    [When("^撤銷故障排除後該會員重送同一異動$")]
    public async Task When排除後重送()
    {
        await FirstAdminSetupSteps.ExecuteAsync(this.Setup.ConnectionString, $"drop trigger reject_revoke on {this._faultTable}");
        await this.When送出撤銷異動();
    }

    [Then("^撤銷情境的會員狀態應完全未改變$")]
    public async Task Then狀態未改變() => Assert.Equal(this._snapshot, await this.MemberStateAsync());

    [Then("^撤銷情境的回應應為成功$")]
    public void Then成功() => Assert.True(testBase.LastResponse!.IsSuccessStatusCode, $"狀態碼 {(int)testBase.LastResponse.StatusCode}");

    [Then("^該會員的第三方 Token 應全部已撤銷$")]
    public async Task ThenToken已撤銷() => Assert.Equal([OpenIddictConstants.Statuses.Revoked], await this.OAuthStatusesAsync("openiddict_tokens"));

    [Then("^該會員的第三方授權應仍有效$")]
    public async Task Then授權仍有效() => Assert.Equal([OpenIddictConstants.Statuses.Valid], await this.OAuthStatusesAsync("openiddict_authorizations"));

    private async Task<List<string>> OAuthStatusesAsync(string table)
    {
        var subject = (await this.MemberAsync()).Id.ToString();
        // table 只來自本類別的兩個常值。
        var sql = "select status as \"Value\" from " + table + " where subject = {0} order by id";
        return await this.DbAsync(db => db.Database.SqlQueryRaw<string>(sql, subject).ToListAsync());
    }

    // 串成多行字串，斷言失敗時看得出是哪一項變了。
    private async Task<string> MemberStateAsync()
    {
        var member = await this.MemberAsync();
        var tokens = string.Join(',', await this.OAuthStatusesAsync("openiddict_tokens"));
        var grants = string.Join(',', await this.OAuthStatusesAsync("openiddict_authorizations"));
        var audits = (await this.LogsAsync()).Count;
        return await this.DbAsync(async db => string.Join('\n',
            $"密碼={member.PasswordHash} 起算={member.PasswordChangedAt:O} 戳記={member.SecurityStamp}",
            "密碼歷史=" + await db.PasswordHistories.CountAsync(entry => entry.MemberId == member.Id),
            "Session=" + string.Join(',', await db.Sessions.Where(s => s.MemberId == member.Id).OrderBy(s => s.Id).Select(s => s.Id + ":" + (s.RevokedAt == null ? "有效" : "已撤銷")).ToListAsync()),
            "信任裝置=" + await db.TrustedDevices.CountAsync(device => device.MemberId == member.Id),
            "權杖=" + string.Join(',', await db.VerificationTokens.Where(t => t.MemberId == member.Id).OrderBy(t => t.Id).Select(t => t.Purpose + ":" + (t.UsedAt == null ? "未使用" : "已使用")).ToListAsync()),
            "Outbox=" + await db.OutboxMessages.CountAsync(message => message.ToEmail == member.Email),
            $"稽核={audits}",
            $"Token={tokens}",
            $"授權={grants}"));
    }
}
