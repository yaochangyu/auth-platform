using System.Net.Http.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #174：並行申請 Email 變更。
public partial class IdentityEditSteps
{
    private int[] _parallelStatuses = [];

    [Given("^放慢變更權杖寫入的測試伺服器$")]
    public Task Given放慢權杖寫入() => testBase.StartAsync(factory => factory.DbInterceptors.Add(new SlowVerificationTokenWrites()));

    [When("^會員 \"([^\"]*)\" 同時申請將 Email 變更為 \"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public async Task When同時申請(string email, string first, string second) =>
        this._parallelStatuses = await Task.WhenAll(new[] { first, second }.Select(newEmail => Task.Run(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
            {
                Content = JsonContent.Create(new { newEmail = this.A(newEmail), currentPassword = "P@ssw0rd2026!" }),
            };
            request.Headers.Add("Cookie", this._cookieByEmail[email]);
            using var response = await testBase.Client.SendAsync(request);
            return (int)response.StatusCode;
        })));

    [Then("^會員 \"([^\"]*)\" 應只有 (\\d+) 個有效的 Email 變更權杖$")]
    public async Task Then有效權杖數(string email, int expected)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var actual = await db.VerificationTokens.CountAsync(token => token.Member!.Email == this.A(email)
            && token.Purpose == VerificationTokenPurpose.EmailChange && token.UsedAt == null && token.ExpiresAt >= now);
        Assert.True(expected == actual, $"有效權杖應為 {expected} 個，實際 {actual} 個；回應 {string.Join(",", this._parallelStatuses)}");
    }

    [Then("^兩次申請的回應狀態碼應為 (\\d+) 與 (\\d+)$")]
    public void Then兩次狀態碼(int first, int second) => Assert.Equal([first, second], this._parallelStatuses.Order().ToArray());

    // 延後寫入新權杖，讓兩個請求都在任一方寫入前查完，競態每次都重現。
    private sealed class SlowVerificationTokenWrites : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<VerificationToken>().Any(entry => entry.State == EntityState.Added))
            {
                await Task.Delay(500, cancellationToken);
            }

            return result;
        }
    }
}
