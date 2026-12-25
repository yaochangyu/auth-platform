using System.Security.Claims;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OAuth;

// #123：授權端點只看第二因子是否存在，故密鑰內容不重要。
[Binding]
public class SuperAdminTwoFactorAuthorizeSteps(AuthServerTestBase testBase, AuthorizeSteps authorize)
{
    [Given("該會員已啟用二階段驗證")]
    public async Task Given已啟用()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        db.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = authorize.MemberId, ProtectedSecret = "x", CreatedAt = now, EnabledAt = now });
        await db.SaveChangesAsync();
    }

    [Given("該會員的第二因子已從資料庫移除")]
    public async Task Given移除()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await db.TwoFactorCredentials.Where(credential => credential.MemberId == authorize.MemberId).ExecuteDeleteAsync());
    }

    [Then("重定向目標應為會員中心的二階段驗證設定頁")]
    public void Then設定頁() =>
        Assert.Equal("https://member.1111.com.tw/two-factor", testBase.LastResponse!.Headers.Location!.AbsoluteUri);

    [Then("該會員不應有任何授權紀錄")]
    public async Task Then無授權紀錄()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        Assert.Empty(await authorizations.FindBySubjectAsync(authorize.MemberId.ToString()).ToListAsync());
    }

    [Then("二階段驗證要求應附原授權網址")]
    public async Task Then附授權網址()
    {
        var body = await testBase.LastResponse!.Content.ReadAsStringAsync();
        Assert.Contains("/errors/two-factor-required", body);
        Assert.Contains("/connect/authorize?", body);
    }
}
