using System.Net.Http.Json;
using IdentityApi.Contracts;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class LogoutAllDevicesSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    [When("使用者攜帶「裝置 A」的 Session Cookie 以密碼 \"([^\"]*)\" 呼叫登出所有裝置 API")]
    public async Task 裝置A呼叫登出所有裝置(string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
        {
            Content = JsonContent.Create(new LogoutAllDevicesRequest(password)),
        };
        request.Headers.Add("Cookie", scenarioContext.Get<string>("sessionCookieA"));
        await testBase.SendAndRecordAsync(request);
    }

    [When("使用者未攜帶 Session Cookie 以密碼 \"([^\"]*)\" 呼叫登出所有裝置 API")]
    public async Task 未攜帶Cookie呼叫登出所有裝置(string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
        {
            Content = JsonContent.Create(new LogoutAllDevicesRequest(password)),
        };
        await testBase.SendAndRecordAsync(request);
    }

    [Given("記下該會員目前的安全戳記")]
    public async Task 記下安全戳記() =>
        scenarioContext.Set(await this.StampOfAsync(scenarioContext.Get<string>("email")), "stampBefore");

    [Then("該會員的安全戳記應與記下的相同")]
    public async Task 安全戳記相同() =>
        Assert.Equal(scenarioContext.Get<string>("stampBefore"), await this.StampOfAsync(scenarioContext.Get<string>("email")));

    [Given("該會員已授權第三方應用程式，產生 (\\d+) 筆有效的 OAuth token 與 (\\d+) 筆有效的 OAuth authorization")]
    public async Task 該會員種入OAuth資料(int tokens, int authorizations) =>
        await this.SeedOAuthAsync(scenarioContext.Get<string>("email"), tokens, authorizations);

    [Given("另一位會員已授權第三方應用程式，產生 (\\d+) 筆有效的 OAuth token 與 (\\d+) 筆有效的 OAuth authorization")]
    public async Task 另一位會員種入OAuth資料(int tokens, int authorizations) =>
        await this.SeedOAuthAsync(scenarioContext.Get<string>("otherEmail"), tokens, authorizations);

    [Then("該會員應有 (\\d+) 筆已撤銷的 OAuth token 與 (\\d+) 筆已撤銷的 OAuth authorization")]
    public async Task 該會員OAuth已撤銷(int tokens, int authorizations) =>
        await this.AssertOAuthAsync(scenarioContext.Get<string>("email"), "revoked", tokens, authorizations);

    [Then("該會員應仍有 (\\d+) 筆有效的 OAuth token 與 (\\d+) 筆有效的 OAuth authorization")]
    public async Task 該會員OAuth仍有效(int tokens, int authorizations) =>
        await this.AssertOAuthAsync(scenarioContext.Get<string>("email"), "valid", tokens, authorizations);

    [Then("另一位會員應仍有 (\\d+) 筆有效的 OAuth token 與 (\\d+) 筆有效的 OAuth authorization")]
    public async Task 另一位會員OAuth仍有效(int tokens, int authorizations) =>
        await this.AssertOAuthAsync(scenarioContext.Get<string>("otherEmail"), "valid", tokens, authorizations);

    [Then("系統應為該會員寫入 (\\d+) 筆登出所有裝置通知 Outbox 訊息")]
    public async Task 通知信數量(int expected)
    {
        var email = scenarioContext.Get<string>("email");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var count = await db.OutboxMessages.CountAsync(m => m.ToEmail == email && m.Subject == LogoutAllDevicesHandler.NotificationSubject);
        Assert.Equal(expected, count);
    }

    private async Task<string> StampOfAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.Where(m => m.Email == email).Select(m => m.SecurityStamp).SingleAsync();
    }

    private async Task SeedOAuthAsync(string email, int tokens, int authorizations)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var subject = (await db.Members.Where(m => m.Email == email).Select(m => m.Id).SingleAsync()).ToString();
        string? authorizationId = null;
        for (var i = 0; i < authorizations; i++)
        {
            authorizationId = Guid.NewGuid().ToString();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO openiddict_authorizations (id, subject, status, type) VALUES ({authorizationId}, {subject}, 'valid', 'permanent')");
        }

        for (var i = 0; i < tokens; i++)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO openiddict_tokens (id, authorization_id, subject, status, type) VALUES ({Guid.NewGuid().ToString()}, {authorizationId}, {subject}, 'valid', 'refresh_token')");
        }
    }

    // 先斷言筆數（種入幾筆就該有幾筆），再斷言狀態，避免撈到 0 筆而假綠。
    private async Task AssertOAuthAsync(string email, string status, int tokens, int authorizations)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var subject = (await db.Members.Where(m => m.Email == email).Select(m => m.Id).SingleAsync()).ToString();

        var tokenStatuses = await db.Database.SqlQuery<string>($"SELECT status AS \"Value\" FROM openiddict_tokens WHERE subject = {subject}").ToListAsync();
        var authorizationStatuses = await db.Database.SqlQuery<string>($"SELECT status AS \"Value\" FROM openiddict_authorizations WHERE subject = {subject}").ToListAsync();

        Assert.Equal(tokens, tokenStatuses.Count);
        Assert.Equal(authorizations, authorizationStatuses.Count);
        Assert.All(tokenStatuses, s => Assert.Equal(status, s));
        Assert.All(authorizationStatuses, s => Assert.Equal(status, s));
    }
}
