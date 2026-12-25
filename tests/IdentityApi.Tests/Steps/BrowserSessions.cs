using System.Security.Claims;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 「會員甲在瀏覽器 X 的 Session」跨兩種測試伺服器共用：以 Session Id 直接查資料庫。
[Binding]
public class BrowserSessions(ScenarioContext scenarioContext)
{
    // 同一時刻可能有多筆 Session（假時鐘），以 Cookie 票證內的識別碼辨認。
    public static void Remember(ScenarioContext scenarioContext, string browser, WebApplicationFactory<Program> factory, string cookiePair)
    {
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = options.TicketDataFormat.Unprotect(cookiePair.Split('=', 2)[1])!;
        scenarioContext.Set(Guid.Parse(ticket.Principal.FindFirstValue(SessionClaimTypes.ClaimType)!), $"session:{browser}");
    }

    [Then("^會員甲在瀏覽器 (.) 的 Session 應已撤銷$")]
    public async Task Then已撤銷(string browser) => Assert.True(await this.IsRevokedAsync(browser));

    [Then("^會員甲在瀏覽器 (.) 的 Session 應仍有效$")]
    public async Task Then仍有效(string browser) => Assert.False(await this.IsRevokedAsync(browser));

    private async Task<bool> IsRevokedAsync(string browser) =>
        (bool)(await QueryAsync("select revoked_at is not null from sessions where id = @id", scenarioContext.Get<Guid>($"session:{browser}")))!;

    private static async Task<object?> QueryAsync(string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync();
    }
}
