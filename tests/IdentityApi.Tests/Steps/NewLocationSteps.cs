using System.Net.Http.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class NewLocationSteps(PostgreSqlTestBase testBase)
{
    private string _lastNotificationBody = string.Empty;

    [Given("^會員 \"([^\"]*)\" 在 (\\d+) 天前曾從國家 \"([^\"]*)\" 以 \"([^\"]*)\"、\"([^\"]*)\" 裝置成功登入$")]
    public Task Given曾成功登入(string email, int days, string country, string device, string os) =>
        this.SeedAttemptAsync(email, days, country, device, os, succeeded: true);

    [Given("^會員 \"([^\"]*)\" 在 (\\d+) 天前曾從國家 \"([^\"]*)\" 以 \"([^\"]*)\"、\"([^\"]*)\" 裝置登入失敗$")]
    public Task Given曾登入失敗(string email, int days, string country, string device, string os) =>
        this.SeedAttemptAsync(email, days, country, device, os, succeeded: false);

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 使用 \"([^\"]*)\" 登入$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 從 IP \"([^\"]*)\" 使用 \"([^\"]*)\" 登入$")]
    public async Task When以瀏覽器別名登入(string email, string password, string ip, string browser)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password, null)),
        };
        request.Headers.Add("X-Forwarded-For", ip);
        var userAgent = TestUserAgents.ByAlias[browser];
        if (userAgent.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        await testBase.SendAndRecordAsync(request);
    }

    [Then("會員 \"([^\"]*)\" 應收到 (\\d+) 封主旨為 \"([^\"]*)\" 的通知信")]
    public async Task Then收到通知信(string email, int count, string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var messages = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == email && message.Subject == subject)
            .ToListAsync();
        Assert.Equal(count, messages.Count);
        this._lastNotificationBody = count == 1 ? messages.Single().Body : string.Empty;
    }

    [Then("該通知信內容應包含 \"([^\"]*)\"")]
    public void Then通知信內容(string text) => Assert.Contains(text, this._lastNotificationBody);

    [Given("會員 \"([^\"]*)\" 的手機號碼為 \"([^\"]*)\"")]
    public async Task Given手機號碼(string email, string phone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == email);
        member.PhoneNumber = phone;
        member.PhoneVerifiedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    [Then("該通知信內容不應包含 \"([^\"]*)\"")]
    public void Then通知信不含(string text) => Assert.DoesNotContain(text, this._lastNotificationBody);

    [Then("該通知信內容應包含目前時間的台北時間表示")]
    public void Then通知信含台北時間() =>
        Assert.Contains(
            testBase.TimeProvider.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm"),
            this._lastNotificationBody);

    private async Task SeedAttemptAsync(string email, int daysAgo, string country, string device, string os, bool succeeded)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == email)).Id;
        db.LoginAttempts.Add(new LoginAttempt
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            OccurredAt = testBase.TimeProvider.GetUtcNow() - TimeSpan.FromDays(daysAgo),
            Succeeded = succeeded,
            FailureReason = succeeded ? null : "invalid-password",
            Method = "password",
            IpAddress = "192.0.2.50",
            CountryCode = country == "未知" ? null : country,
            DeviceType = device,
            OperatingSystem = os,
            Browser = "Chrome",
        });
        await db.SaveChangesAsync();
    }
}
