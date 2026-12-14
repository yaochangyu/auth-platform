using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class BearerSessionSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private readonly List<Guid> _sessionIds = [];
    private Guid _otherMemberSessionId;

    private Member Member => scenarioContext.Get<Member>("member");

    [Given("該會員有一個有效的行動端 Session")]
    [Given("該會員另有一個有效的行動端 Session")]
    public async Task Given有效Session() => this._sessionIds.Add(await this.InsertSessionAsync(this.Member.Id));

    [Given("另一位會員有一個有效的行動端 Session")]
    public async Task Given另一位會員Session()
    {
        var other = await MemberSeeder.SeedMemberAsync(testBase.Factory, $"other_{Guid.NewGuid():N}@example.com", MemberStatus.Active);
        this._otherMemberSessionId = await this.InsertSessionAsync(other.Id);
    }

    [Given("授權中心已為該會員簽發綁定該 Session 的 Bearer Token")]
    public void Given綁定第一個Session() => this.SetToken(this._sessionIds[0]);

    [Given("授權中心已為該會員簽發綁定另一個 Session 的 Bearer Token")]
    public void Given綁定第二個Session() => this.SetToken(this._sessionIds[1]);

    [Given("授權中心已為該會員簽發綁定另一位會員 Session 的 Bearer Token")]
    public void Given綁定他人Session() => this.SetToken(this._otherMemberSessionId);

    [Given("授權中心已為該會員簽發綁定不存在 Session 的 Bearer Token")]
    public void Given綁定不存在Session() => this.SetToken(Guid.NewGuid());

    [Given("授權中心已為該會員簽發 sid 格式不正確的 Bearer Token")]
    public void Given無效Sid() =>
        scenarioContext.Set(TestJwtIssuer.Create(this.Member.Id, "openid profile", sessionId: "not-a-guid"), "bearerToken");

    [Given("該行動端 Session 已被撤銷")]
    public Task Given撤銷() => this.UpdateFirstSessionAsync(s => s.RevokedAt = testBase.TimeProvider.GetUtcNow(), "撤銷");

    [Given("該行動端 Session 的最後活動時間為 (.+)前")]
    public Task Given最後活動時間(string age)
    {
        var lastSeen = testBase.TimeProvider.GetUtcNow() - ParseAge(age);
        return this.UpdateFirstSessionAsync(s => s.LastSeenAt = lastSeen, "調整最後活動時間");
    }

    [Given("該行動端 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前")]
    public Task Given建立於30天前()
    {
        var now = testBase.TimeProvider.GetUtcNow();
        return this.UpdateFirstSessionAsync(
            s =>
            {
                s.CreatedAt = now - TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1);
                s.LastSeenAt = now - TimeSpan.FromMinutes(1);
            },
            "調整建立時間");
    }

    [Then("該行動端 Session 的最後活動時間應為目前時間")]
    public async Task Then活動時間為現在() =>
        Assert.InRange(((await this.ReadFirstSessionAsync()).LastSeenAt - testBase.TimeProvider.GetUtcNow()).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));

    [Then("該行動端 Session 的最後活動時間應維持為 (.+)前")]
    public async Task Then活動時間維持(string age) =>
        Assert.InRange(
            ((await this.ReadFirstSessionAsync()).LastSeenAt - (testBase.TimeProvider.GetUtcNow() - ParseAge(age))).Duration(),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(1));

    private void SetToken(Guid sessionId) =>
        scenarioContext.Set(TestJwtIssuer.Create(this.Member.Id, "openid profile", sessionId: sessionId.ToString()), "bearerToken");

    private async Task<Guid> InsertSessionAsync(Guid memberId)
    {
        var now = testBase.TimeProvider.GetUtcNow();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = new Session { Id = Guid.NewGuid(), MemberId = memberId, CreatedAt = now, LastSeenAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private async Task<Session> ReadFirstSessionAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == this._sessionIds[0]);
    }

    private async Task UpdateFirstSessionAsync(Action<Session> change, string description)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == this._sessionIds[0]);
        Assert.True(session is not null, $"找不到要{description}的 Session");
        change(session!);
        await db.SaveChangesAsync();
    }

    private static TimeSpan ParseAge(string text)
    {
        var total = TimeSpan.Zero;
        foreach (Match match in Regex.Matches(text, @"(\d+) ?(天|小時|分鐘)"))
        {
            var value = int.Parse(match.Groups[1].Value);
            total += match.Groups[2].Value switch
            {
                "天" => TimeSpan.FromDays(value),
                "小時" => TimeSpan.FromHours(value),
                _ => TimeSpan.FromMinutes(value),
            };
        }

        return total;
    }
}
