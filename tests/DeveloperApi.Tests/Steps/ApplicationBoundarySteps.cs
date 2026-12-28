using System.Net;
using System.Text.Json;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ApplicationBoundarySteps(DeveloperApiTestBase testBase)
{
    private string? _keyDirectory;

    [Given("測試伺服器改以暫存金鑰目錄重新啟動")]
    public async Task Given暫存金鑰目錄()
    {
        this._keyDirectory = Path.Combine(Path.GetTempPath(), "dp-" + Guid.NewGuid().ToString("N"));
        await testBase.StopAsync();
        testBase.Start(factory => factory.Settings["Auth:DataProtectionKeyDirectory"] = this._keyDirectory);
    }

    [Then("以該金鑰目錄與應用名稱 \"([^\"]*)\" 可解開專案 \"([^\"]*)\" 保存的 API Secret")]
    public async Task Then可解開(string applicationName, string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[project];
        var key = await dbContext.ApiKeys.AsNoTracking().SingleAsync(k => k.ApplicationId == id);

        // 模擬另一個行程：只靠金鑰目錄與應用名稱還原，不沿用受測服務記憶體中的金鑰。
        var provider = DataProtectionProvider.Create(
            new DirectoryInfo(this._keyDirectory!),
            builder => builder.SetApplicationName(applicationName));
        Assert.StartsWith("as_", provider.CreateProtector("DeveloperApi.ApiKeySecret").Unprotect(key.SecretProtected));
    }

    [AfterScenario]
    public void Cleanup()
    {
        if (this._keyDirectory is not null && Directory.Exists(this._keyDirectory))
        {
            Directory.Delete(this._keyDirectory, true);
        }
    }

    [Given("測試伺服器改以信任網段 \"([^\"]*)\" 重新啟動")]
    public async Task Given信任網段(string network)
    {
        await testBase.StopAsync();
        testBase.Start(factory => factory.Settings["Auth:TrustedNetworks:0"] = network);
    }

    [Given("連線沒有來源位址")]
    public void Given沒有來源位址() => testBase.Factory.RemoteIp = null;

    [Given("測試伺服器改以 Secret 過渡期 (\\d+) 小時重新啟動")]
    public async Task Given調整過渡期(int hours)
    {
        await testBase.StopAsync();
        testBase.Start(factory => factory.Settings["OAuthClient:SecretGraceHours"] = hours.ToString());
    }

    [When("開發者 \"([^\"]*)\" 透過受信任代理轉送 IP \"([^\"]*)\" 將專案 \"([^\"]*)\" 設為 Confidential Client，範疇 \"([^\"]*)\"")]
    public Task When受信任代理轉送(string developer, string forwardedIp, string project, string scope)
    {
        testBase.Factory.RemoteIp = IPAddress.Parse(DeveloperApiWebApplicationFactory.TrustedProxyIp);
        return testBase.SendAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client",
            testBase.TokenFor(developer),
            new
            {
                clientType = "Confidential",
                redirectUris = new[] { "https://app.example.com/callback" },
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes = new[] { scope },
            },
            new Dictionary<string, string> { ["X-Forwarded-For"] = forwardedIp });
    }

    [When("開發者 \"([^\"]*)\" 從受信任網段內的代理 \"([^\"]*)\" 轉送 IP \"([^\"]*)\" 為專案 \"([^\"]*)\" 產生 Client Secret")]
    public Task When受信任網段轉送(string developer, string proxyIp, string forwardedIp, string project)
    {
        testBase.Factory.RemoteIp = IPAddress.Parse(proxyIp);
        return testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client/secrets",
            testBase.TokenFor(developer),
            headers: new Dictionary<string, string> { ["X-Forwarded-For"] = forwardedIp });
    }

    [Then("Problem Details 的類型應為 \"([^\"]*)\"")]
    public void Then類型(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("type").GetString());

    [Then("Auth Server 中專案 \"([^\"]*)\" 的 Client 是否允許 Refresh Token 應為 \"(是|否)\"")]
    public async Task Then是否允許RefreshToken(string project, string expected)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = (await applications.FindByClientIdAsync(testBase.ClientIds[project]))!;
        Assert.Equal(expected == "是", await applications.HasPermissionAsync(application, OpenIddictConstants.Permissions.GrantTypes.RefreshToken));
    }

    [Then("Auth Server 中專案 \"([^\"]*)\" 的 Client 應標記為待審核")]
    public async Task Then待審核(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = (await applications.FindByClientIdAsync(testBase.ClientIds[project]))!;
        var properties = await applications.GetPropertiesAsync(application);
        Assert.True(properties.TryGetValue(AuthShared.ClientProperties.PendingApproval, out var value) && value.ValueKind == JsonValueKind.True);
    }

    [When("開發者 \"([^\"]*)\" 以空字串的 Logo、官網與團隊建立專案 \"([^\"]*)\"")]
    public Task When空字串建立(string developer, string name) =>
        testBase.SendAsync(HttpMethod.Post, "/api/v1/applications", testBase.TokenFor(developer), new
        {
            name,
            description = "測試用簡介",
            contactEmail = "dev@example.com",
            logoUrl = "",
            homepageUrl = "",
            purpose = "串接平台單一登入服務",
            organizationName = "",
            oauthClient = new
            {
                clientType = "Public",
                redirectUris = new[] { "https://app.example.com/callback" },
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes = new[] { "openid" },
            },
        });

    [Then("回應的 logoUrl、homepageUrl、organizationName 應為 null")]
    public void Then選填為Null()
    {
        foreach (var property in new[] { "logoUrl", "homepageUrl", "organizationName" })
        {
            Assert.Equal(JsonValueKind.Null, testBase.LastBody.GetProperty(property).ValueKind);
        }
    }

    [Then("清單中專案 \"([^\"]*)\" 的生效中與待審欄位應為空陣列")]
    public void Then清單欄位為空陣列(string project)
    {
        var list = testBase.LastBody.ValueKind == JsonValueKind.Array ? testBase.LastBody : testBase.LastBody.GetProperty("items");
        var item = list.EnumerateArray().Single(a => a.GetProperty("name").GetString() == project);
        foreach (var property in new[] { "approvedFieldConsents", "pendingFieldConsents" })
        {
            Assert.Equal(JsonValueKind.Array, item.GetProperty(property).ValueKind);
            Assert.Equal(0, item.GetProperty(property).GetArrayLength());
        }
    }

    [Then("清單中專案 \"([^\"]*)\" 的待審欄位應為 \"([^\"]*)\"")]
    public void Then清單待審欄位(string project, string field)
    {
        var list = testBase.LastBody.ValueKind == JsonValueKind.Array ? testBase.LastBody : testBase.LastBody.GetProperty("items");
        var item = list.EnumerateArray().Single(a => a.GetProperty("name").GetString() == project);
        Assert.Equal([field], item.GetProperty("pendingFieldConsents").EnumerateArray().Select(c => c.GetProperty("field").GetString()));
    }
}
