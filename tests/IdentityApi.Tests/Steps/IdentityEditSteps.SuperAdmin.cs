using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 超級管理員強制二階段驗證（#123），沿用身分編輯步驟的 Email 別名、Cookie 與第二因子狀態。
public partial class IdentityEditSteps
{
    private List<int> _disableStatuses = [];

    [Given("^會員 \"([^\"]*)\" 的角色為 \"([^\"]*)\"$")]
    public Task Given角色(string email, string role) => this.UpdateMemberAsync(this.A(email), member =>
    {
        member.Role = role;
        if (role == MemberRoles.Employee)
        {
            member.AuthSource = AuthSources.Ldap;
            member.PasswordHash = null;
            member.LdapEntryUuid ??= Guid.NewGuid();
        }
    });

    [Given("^會員 \"([^\"]*)\" 的密碼已於 (\\d+) 天前設定$")]
    public Task Given密碼設定於(string email, int days) =>
        this.UpdateMemberAsync(this.A(email), member => member.PasswordChangedAt = testBase.TimeProvider.GetUtcNow().AddDays(-days));

    [When("^以該 Session Cookie 呼叫 \"(GET|POST|PUT|PATCH|DELETE)\" \"([^\"]*)\"$")]
    public Task When以Cookie呼叫(string method, string path) =>
        // 寫入請求送 {}：完全沒有內容會得到 415，分不出是否通過限制。
        this.PostJsonAsync(path, new { }, this._cookieByEmail.Values.Single(), null, new HttpMethod(method));

    [Then("^回應的錯誤類型不應為 \"([^\"]*)\"$")]
    public void Then錯誤類型不應為(string type) => Assert.NotEqual(type, testBase.LastProblemDetails?.Type);

    [When("^會員 \"([^\"]*)\" 以正確密碼與有效的第二因子解除 \"(Authenticator|Email 驗證碼)\"$")]
    public async Task When解除因子(string email, string factor)
    {
        if (factor == "Authenticator")
        {
            await this.DisableAsync(email, "P@ssw0rd2026!", this.CodeNow(email), null);
            return;
        }

        await this.When寄出Email驗證碼(email, "P@ssw0rd2026!", "驗證");
        Assert.Equal(HttpStatusCode.NoContent, testBase.LastResponse!.StatusCode);
        await this.ManageAsync(email, "解除 Email 驗證碼", new { currentPassword = "P@ssw0rd2026!", emailCode = await this.RecentEmailCodeAsync(email) });
    }

    [Then("^會員 \"([^\"]*)\" 的二階段驗證狀態應為已啟用$")]
    public async Task Then狀態為已啟用(string email) => Assert.True((await this.GetStatusAsync(email)).GetProperty("enabled").GetBoolean());

    // 測試先鎖住兩筆因子資料列，讓兩個請求停在寫入前：沒有會員列鎖時兩邊都已判斷過「另一種還在」，放開後會雙雙成功。
    [When("^會員 \"([^\"]*)\" 的兩種第二因子解除請求同時進行$")]
    public async Task When並行解除(string email)
    {
        var memberId = await this.MemberIdAsync(email);
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand(
            $"select 1 from two_factor_credentials where member_id = '{memberId}' for update; select 1 from email_otp_factors where member_id = '{memberId}' for update", connection, transaction))
        {
            await hold.ExecuteNonQueryAsync();
        }

        // 用復原碼當第二因子：驗證階段不碰被鎖住的資料列。
        Task<HttpResponseMessage> Send(string path, int recovery)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{TwoFactorBase}/{path}")
            {
                Content = JsonContent.Create(new { currentPassword = "P@ssw0rd2026!", recoveryCode = this._recoveryByEmail[email][recovery] }),
            };
            request.Headers.Add("Cookie", this._cookieByEmail[email]);
            return testBase.Client.SendAsync(request);
        }

        var pending = new[] { Send("disable", 0), Send("email-otp/disable", 1) };

        // 只數直接或間接被本測試擋住的連線：資料庫由整個測試回合共用。
        const string sql = """
            with recursive blocked(pid) as (
                select pid from pg_stat_activity where pg_backend_pid() = any(pg_blocking_pids(pid))
                union
                select activity.pid from pg_stat_activity activity, blocked where blocked.pid = any(pg_blocking_pids(activity.pid))
            )
            select count(*) from blocked
            """;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var count = new NpgsqlCommand(sql, connection, transaction);
            var waiting = (long)(await count.ExecuteScalarAsync())!;
            if (waiting == 2)
            {
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, $"等鎖的請求應為 2，實際 {waiting}");
            await Task.Delay(50);
        }

        await transaction.RollbackAsync();
        this._disableStatuses = [.. (await Task.WhenAll(pending)).Select(response => (int)response.StatusCode)];
    }

    [Then("^兩個解除回應應為一個 204 與一個 409$")]
    public void Then並行解除結果() => Assert.Equal([204, 409], this._disableStatuses.Order());

    // 真實的社群登入流程（假提供者）；綁定關係直接寫入資料庫。
    [Given("^會員 \"([^\"]*)\" 沒有密碼，並以綁定的社群帳號登入$")]
    public async Task Given社群登入(string email)
    {
        await testBase.StopAsync();
        await testBase.StartAsync(factory => factory.SocialProviders.Add("google"));
        var subject = $"g-{this._suffix}";
        await this.UpdateMemberAsync(this.A(email), member => member.PasswordHash = null);
        var memberId = await this.MemberIdAsync(email);
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            db.ExternalIdentities.Add(new ExternalIdentity
            {
                Id = Guid.NewGuid(), MemberId = memberId, Provider = "google", Subject = subject, LinkedAt = testBase.TimeProvider.GetUtcNow(),
            });
            await db.SaveChangesAsync();
        }

        testBase.Factory.FakeIdp.User = new FakeUser(subject, this.A(email), true, "社群管理員");
        using var client = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var start = await client.GetAsync("/api/v1/auth/external/google/login");
        using var request = new HttpRequestMessage(HttpMethod.Get, testBase.Factory.FakeIdp.Authorize(start.Headers.Location!));
        request.Headers.Add("Cookie", string.Join("; ", start.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0])));
        using var response = await client.SendAsync(request);
        this._cookieByEmail[email] = response.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
    }

    [Given("^會員 \"([^\"]*)\" 以忘記密碼把密碼重設為 \"([^\"]*)\"$")]
    public async Task Given忘記密碼重設(string email, string password)
    {
        using var forgot = await testBase.Client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = this.A(email) });
        Assert.True(forgot.IsSuccessStatusCode, $"忘記密碼失敗 {(int)forgot.StatusCode}");
        string body;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            body = (await db.OutboxMessages.AsNoTracking().Where(message => message.ToEmail == this.A(email))
                .OrderByDescending(message => message.CreatedAt).FirstAsync()).Body;
        }

        var token = Regex.Match(body, @"token=([\w%\-]+)", RegexOptions.IgnoreCase).Groups[1].Value;
        using var reset = await testBase.Client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new { verificationToken = Uri.UnescapeDataString(token), newPassword = password, confirmPassword = password });
        Assert.True(reset.IsSuccessStatusCode, $"重設密碼失敗 {(int)reset.StatusCode}：{await reset.Content.ReadAsStringAsync()}");
    }

    private async Task<Guid> MemberIdAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return (await db.Members.AsNoTracking().SingleAsync(member => member.Email == this.A(email))).Id;
    }
}
