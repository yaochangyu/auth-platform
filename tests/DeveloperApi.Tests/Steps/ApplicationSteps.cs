using System.Text.Json;
using AuthShared;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ApplicationSteps(DeveloperApiTestBase testBase)
{
    [When("開發者 \"([^\"]*)\" 建立應用專案，名稱 \"([^\"]*)\"、簡介 \"([^\"]*)\"、聯絡 Email \"([^\"]*)\"")]
    public Task When建立專案(string developer, string name, string description, string email) =>
        this.CreateAsync(developer, name, description, email, null, null, "串接平台單一登入服務", null, "Confidential", ["https://app.example.com/callback"], ["openid", "profile"]);

    [When("開發者 \"([^\"]*)\" 建立應用專案，名稱 \"([^\"]*)\"、簡介 \"([^\"]*)\"、聯絡 Email \"([^\"]*)\"，Logo \"([^\"]*)\"、官網 \"([^\"]*)\"")]
    public Task When建立專案含選填(string developer, string name, string description, string email, string logo, string homepage) =>
        this.CreateAsync(developer, name, description, email, logo, homepage, "串接平台單一登入服務", "測試數位團隊", "Confidential", ["https://app.example.com/callback"], ["openid", "profile"]);

    [When("開發者 \"([^\"]*)\" 送出完整申請單，名稱 \"([^\"]*)\"、簡介 \"([^\"]*)\"、聯絡 Email \"([^\"]*)\"、用途 \"([^\"]*)\"、團隊 \"([^\"]*)\"、Client 類型 \"([^\"]*)\"、Redirect URIs \"([^\"]*)\"、範疇 \"([^\"]*)\"")]
    public Task When送出完整申請單(
        string developer, string name, string description, string email, string purpose, string organization, string clientType, string redirectUris, string scopes) =>
        this.CreateAsync(
            developer,
            name,
            description,
            email,
            null,
            null,
            purpose,
            organization.Length == 0 ? null : organization,
            clientType,
            redirectUris.Length == 0 ? [] : redirectUris.Split('、'),
            scopes.Length == 0 ? [] : scopes.Split('、'));

    [Given("開發者 \"([^\"]*)\" 已建立專案 \"([^\"]*)\"")]
    public async Task Given已建立專案(string developer, string name)
    {
        await this.CreateAsync(developer, name, "測試用簡介", "dev@example.com", null, null, "串接平台單一登入服務", null, "Public", ["https://app.example.com/callback"], ["openid", "profile"]);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
        testBase.ApplicationIds[name] = testBase.LastBody.GetProperty("id").GetGuid();
        testBase.ClientIds[name] = testBase.LastBody.GetProperty("clientId").GetString()!;

        // 時間是假的且不會自己前進；推進一秒讓「新到舊」排序有確定的先後。
        testBase.Factory.TimeProvider.Advance(TimeSpan.FromSeconds(1));
    }

    [Given("專案 \"([^\"]*)\" 已通過管理員審核")]
    public async Task Given專案已通過審核(string name)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(app => app.Status, ApplicationStatus.Active));

        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await clients.FindByClientIdAsync(testBase.ClientIds[name]) is { } client)
        {
            var descriptor = new OpenIddictApplicationDescriptor();
            await clients.PopulateAsync(descriptor, client);
            descriptor.Properties.Remove(ClientProperties.PendingApproval);
            await clients.UpdateAsync(client, descriptor);
        }
    }

    [Given("專案 \"([^\"]*)\" 已被管理員退件，原因 \"([^\"]*)\"")]
    public async Task Given專案已退件(string name, string reason)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var id = testBase.ApplicationIds[name];
        await dbContext.Applications.Where(app => app.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(app => app.Status, ApplicationStatus.Rejected)
                .SetProperty(app => app.ReviewComment, reason)
                .SetProperty(app => app.ReviewedAt, testBase.Factory.TimeProvider.GetUtcNow()));
    }

    [When("開發者 \"([^\"]*)\" 檢視專案 \"([^\"]*)\"")]
    public Task When檢視專案(string developer, string name) =>
        testBase.SendAsync(HttpMethod.Get, $"/api/v1/applications/{testBase.ApplicationIds[name]}", testBase.TokenFor(developer));

    [When("開發者 \"([^\"]*)\" 將專案 \"([^\"]*)\" 更新為名稱 \"([^\"]*)\"")]
    public Task When更新專案(string developer, string project, string newName) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}",
            testBase.TokenFor(developer),
            BasicRequest(newName, "更新後的簡介", "dev@example.com", null, null, "更新後的業務說明", null));

    [When("開發者 \"([^\"]*)\" 將專案 \"([^\"]*)\" 修改為名稱 \"([^\"]*)\"、用途 \"([^\"]*)\" 並重新送出審核")]
    public Task When重新送審(string developer, string project, string newName, string newPurpose) =>
        testBase.SendAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/resubmit",
            testBase.TokenFor(developer),
            FullRequest(newName, "補充後的簡介", "dev@example.com", null, null, newPurpose, "重送團隊", "Confidential", ["https://app.example.com/v2/callback"], ["openid", "profile", "email"]));

    [When("以 (.*) 取得專案清單")]
    public Task When以指定Token取得清單(string tokenCase)
    {
        var member = Guid.NewGuid();
        var token = tokenCase switch
        {
            "未帶 Access Token" => null,
            "偽造的 Access Token" => "forged.access.token",
            "已過期的 Access Token" => TestJwtIssuer.Create(member, lifetime: TimeSpan.FromMinutes(-10)),
            "使用未知金鑰簽署的 Access Token" => TestJwtIssuer.Create(member, signingKey: new RsaSecurityKey(System.Security.Cryptography.RSA.Create(2048)) { KeyId = "test-key" }),
            "sub 不是有效會員識別碼的 Access Token" => TestJwtIssuer.CreateWithSubject("not-a-member-id"),
            "缺少 developer_api 範疇的 Access Token" => TestJwtIssuer.Create(member, scope: "openid profile email"),
            _ => throw new ArgumentOutOfRangeException(nameof(tokenCase), tokenCase, "未知的 Token 情況"),
        };
        return testBase.SendAsync(HttpMethod.Get, "/api/v1/applications", token);
    }

    [Then("回應的專案名稱應為 \"([^\"]*)\"")]
    public void Then專案名稱(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("name").GetString());

    [Then("回應的專案應有系統產生的 clientId")]
    public void ThenClientId() => Assert.False(string.IsNullOrWhiteSpace(testBase.LastBody.GetProperty("clientId").GetString()));

    [Then("回應的專案狀態應為 \"([^\"]*)\"")]
    public void Then專案狀態(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("status").GetString());

    [Then("回應的專案用途應為 \"([^\"]*)\"")]
    public void Then專案用途(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("purpose").GetString());

    [Then("回應的專案團隊應為 \"([^\"]*)\"")]
    public void Then專案團隊(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("organizationName").GetString());

    [Then("回應的專案 Logo 應為 \"([^\"]*)\"")]
    public void Then專案Logo(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("logoUrl").GetString());

    [Then("回應的專案官網應為 \"([^\"]*)\"")]
    public void Then專案官網(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("homepageUrl").GetString());

    [Then("Auth Server 中該新專案的 Client 應標記為待審核")]
    public async Task ThenClientPendingApproval()
    {
        var clientId = testBase.LastBody.GetProperty("clientId").GetString()!;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = (await applications.FindByClientIdAsync(clientId))!;
        var properties = await applications.GetPropertiesAsync(application);
        Assert.True(properties.TryGetValue(ClientProperties.PendingApproval, out var value) && value.ValueKind == JsonValueKind.True);
    }

    [Then("回應的錯誤應指出欄位 \"([^\"]*)\"")]
    public void Then錯誤欄位(string field)
    {
        // 集合欄位的錯誤鍵會帶索引（例如 redirectUris[0]），以及巢狀欄位（例如 oauthClient.redirectUris[0]）。
        var error = testBase.LastBody.GetProperty("errors").EnumerateObject()
            .FirstOrDefault(property =>
                string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase)
                || property.Name.StartsWith(field + "[", StringComparison.OrdinalIgnoreCase)
                || property.Name.StartsWith(field + ".", StringComparison.OrdinalIgnoreCase));
        Assert.True(error.Name is not null, $"errors 應包含欄位 {field}");

        // 訊息會直接顯示在畫面上，不可退回 FluentValidation 的英文預設訊息。
        Assert.DoesNotContain("The specified condition was not met", error.Value[0].GetString());
    }

    [Then("開發者 \"([^\"]*)\" 的專案清單應為 \"([^\"]*)\"")]
    public async Task Then專案清單(string developer, string expectedNames)
    {
        await testBase.SendAsync(HttpMethod.Get, "/api/v1/applications", testBase.TokenFor(developer));
        var names = testBase.LastBody.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString());
        Assert.Equal(expectedNames.Length == 0 ? [] : expectedNames.Split('、'), names);
    }

    [Then("開發者 \"([^\"]*)\" 檢視專案 \"([^\"]*)\" 的名稱應為 \"([^\"]*)\"")]
    public async Task Then專案名稱為(string developer, string project, string expectedName)
    {
        await this.When檢視專案(developer, project);
        Assert.Equal(expectedName, testBase.LastBody.GetProperty("name").GetString());
    }

    private static object BasicRequest(string name, string description, string email, string? logo, string? homepage, string purpose, string? organizationName) => new
    {
        name,
        description,
        contactEmail = email,
        logoUrl = string.IsNullOrEmpty(logo) ? null : logo,
        homepageUrl = string.IsNullOrEmpty(homepage) ? null : homepage,
        purpose,
        organizationName = string.IsNullOrEmpty(organizationName) ? null : organizationName,
    };

    private static object FullRequest(
        string name,
        string description,
        string email,
        string? logo,
        string? homepage,
        string purpose,
        string? organizationName,
        string clientType,
        string[] redirectUris,
        string[] scopes) => new
        {
            name,
            description,
            contactEmail = email,
            logoUrl = string.IsNullOrEmpty(logo) ? null : logo,
            homepageUrl = string.IsNullOrEmpty(homepage) ? null : homepage,
            purpose,
            organizationName = string.IsNullOrEmpty(organizationName) ? null : organizationName,
            oauthClient = new
            {
                clientType,
                redirectUris,
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes,
            },
        };

    [When("開發者 \"([^\"]*)\" 以空字串的 Logo、官網與團隊建立專案 \"([^\"]*)\"")]
    public Task When空字串建立(string developer, string name) =>
        this.CreateAsync(developer, name, "測試用簡介", "dev@example.com", "", "", "串接平台單一登入服務", "", "Public", ["https://app.example.com/callback"], ["openid"]);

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
        var item = this.ListItem(project);
        foreach (var property in new[] { "approvedFieldConsents", "pendingFieldConsents" })
        {
            Assert.Equal(0, item.GetProperty(property).GetArrayLength());
        }
    }

    [Then("清單中專案 \"([^\"]*)\" 的待審欄位應為 \"([^\"]*)\"")]
    public void Then清單待審欄位(string project, string field) =>
        Assert.Equal([field], this.ListItem(project).GetProperty("pendingFieldConsents").EnumerateArray().Select(c => c.GetProperty("field").GetString()));

    [Given("讀取應用專案時發生未預期的錯誤")]
    public async Task Given未預期的錯誤()
    {
        await testBase.StopAsync();
        testBase.Start(factory => factory.DbInterceptors.Add(new UnexpectedFaultInterceptor()));
    }

    [Then("回應內容不應含有例外訊息與例外型別")]
    public void Then不含例外細節()
    {
        Assert.DoesNotContain(UnexpectedFaultInterceptor.Message, testBase.LastBodyText);
        Assert.DoesNotContain(nameof(InvalidOperationException), testBase.LastBodyText);
    }

    private JsonElement ListItem(string project) =>
        testBase.LastBody.GetProperty("items").EnumerateArray().Single(a => a.GetProperty("name").GetString() == project);

    private Task CreateAsync(
        string developer,
        string name,
        string description,
        string email,
        string? logo,
        string? homepage,
        string purpose,
        string? organizationName,
        string clientType,
        string[] redirectUris,
        string[] scopes) =>
        testBase.SendAsync(
            HttpMethod.Post,
            "/api/v1/applications",
            testBase.TokenFor(developer),
            FullRequest(name, description, email, logo, homepage, purpose, organizationName, clientType, redirectUris, scopes));
}
