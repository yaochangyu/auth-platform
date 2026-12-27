using System.Globalization;
using System.Text.Json;
using E2E.Tests.Support;
using Npgsql;
using Reqnroll;

namespace E2E.Tests.Steps;

[Binding]
public sealed class DeveloperSteps(E2EWorld world)
{
    private const string DeveloperRedirect = "https://developer.1111.com.tw/oauth/callback";
    private const string AdminRedirect = "https://admin.1111.com.tw/oauth/callback";

    private static string[] Split(string text) => text.Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private string? _memberAdminToken;

    private Person Dev(string name) => world.People[name];

    private AppInfo App(string name) => world.Apps[name];

    // ---- 登入與註冊 ----

    [Given("管理員 \"([^\"]*)\" 角色為 admin，已透過授權中心以 admin-web 登入管理後台")]
    public async Task Given管理員(string name)
    {
        var person = await world.SeedMemberAsync(name, null, name, "admin", emailVerified: true);
        await world.LoginAsync(person);
        person.Bearer = await world.FirstPartyTokenAsync(person, "admin-web", AdminRedirect, "openid profile email admin_api");
    }

    [Given("開發者 \"([^\"]*)\" 已透過授權中心以 developer-web 登入開發者後台")]
    public async Task Given開發者(string name)
    {
        var person = await world.SeedMemberAsync(name, null, name, "member", emailVerified: true);
        await world.LoginAsync(person);
        person.Bearer = await world.FirstPartyTokenAsync(person, "developer-web", DeveloperRedirect, "openid profile email developer_api");
    }

    [Given("會員 \"([^\"]*)\" 已註冊並登入會員中心")]
    public async Task Given會員(string name) => await this.RegisterAsync(name, null, name, "member");

    [Given("會員 \"([^\"]*)\" 已註冊並登入會員中心，角色為 member")]
    public async Task Given一般會員(string name) => await this.RegisterAsync(name, null, name, "member");

    [Given("會員 \"([^\"]*)\" 已註冊、完成 Email 驗證並登入會員中心，Email 為 \"([^\"]*)\"，暱稱為 \"([^\"]*)\"")]
    public async Task Given會員含資料(string name, string email, string nickname) => await this.RegisterAsync(name, email, nickname, "member");

    private async Task RegisterAsync(string name, string? email, string nickname, string role)
    {
        var person = await world.SeedMemberAsync(name, email, nickname, role, emailVerified: true);
        await world.LoginAsync(person);
    }

    // ---- 開發者申請 ----

    [When("開發者 \"([^\"]*)\" 送出申請單建立專案 \"([^\"]*)\"，類型 \"([^\"]*)\"，回呼網址 \"([^\"]*)\"，範疇 \"([^\"]*)\"")]
    public Task When送出申請(string dev, string app, string type, string redirects, string scopes) =>
        this.CreateAsync(dev, app, type, redirects, scopes);

    [Given("專案 \"([^\"]*)\" 已由開發者 \"([^\"]*)\" 申請，類型 \"([^\"]*)\"，回呼網址 \"([^\"]*)\"，範疇 \"([^\"]*)\"")]
    public async Task Given已申請(string app, string dev, string type, string redirects, string scopes)
    {
        await this.CreateAsync(dev, app, type, redirects, scopes);
        Assert.Equal(201, (int)world.LastResponse.StatusCode);
    }

    [Given("專案 \"([^\"]*)\" 已由開發者 \"([^\"]*)\" 申請並通過管理員 \"([^\"]*)\" 審核，類型 \"([^\"]*)\"，回呼網址 \"([^\"]*)\"，範疇 \"([^\"]*)\"")]
    public async Task Given已核准(string app, string dev, string admin, string type, string redirects, string scopes)
    {
        await this.Given已申請(app, dev, type, redirects, scopes);
        await this.SetStatusAsync(admin, app, "Active", null);
        Assert.Equal(200, (int)world.LastResponse.StatusCode);
    }

    private async Task CreateAsync(string dev, string app, string type, string redirects, string scopes)
    {
        var redirectUris = Split(redirects);
        var scopeList = Split(scopes);
        await world.SendAsync(world.DeveloperClient, HttpMethod.Post, "/api/v1/applications", Dev(dev).Bearer, json: new
        {
            name = app,
            description = "E2E 測試專案",
            contactEmail = Dev(dev).Email,
            logoUrl = (string?)null,
            homepageUrl = "https://shop.example.com",
            purpose = "整合會員登入",
            organizationName = (string?)null,
            oAuthClient = new { clientType = type, redirectUris, postLogoutRedirectUris = Array.Empty<string>(), scopes = scopeList },
        });
        if (world.LastResponse.StatusCode != System.Net.HttpStatusCode.Created)
        {
            return;
        }

        var body = world.Json();
        world.Apps[app] = new AppInfo
        {
            Name = app,
            Id = body.GetProperty("id").GetGuid(),
            ClientId = body.GetProperty("clientId").GetString()!,
            Owner = dev,
            RedirectUris = redirectUris,
            Scopes = scopeList,
        };
    }

    [Then("專案 \"([^\"]*)\" 的狀態應為 \"([^\"]*)\"")]
    public async Task Then狀態(string app, string status)
    {
        var info = App(app);
        await world.SendAsync(world.DeveloperClient, HttpMethod.Get, $"/api/v1/applications/{info.Id}", Dev(info.Owner).Bearer);
        Assert.Equal(200, (int)world.LastResponse.StatusCode);
        Assert.Equal(status, world.Json().GetProperty("status").GetString());
    }

    [When("開發者 \"([^\"]*)\" 以完整申請單（官網改為 \"([^\"]*)\"）重新送審專案 \"([^\"]*)\"")]
    public async Task When重新送審(string dev, string homepage, string app)
    {
        var info = App(app);
        await world.SendAsync(world.DeveloperClient, HttpMethod.Post, $"/api/v1/applications/{info.Id}/resubmit", Dev(dev).Bearer, json: new
        {
            name = app,
            description = "E2E 測試專案（修正後）",
            contactEmail = Dev(dev).Email,
            logoUrl = (string?)null,
            homepageUrl = homepage,
            purpose = "整合會員登入",
            organizationName = (string?)null,
            oAuthClient = new
            {
                clientType = "Confidential",
                redirectUris = info.RedirectUris,
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes = info.Scopes,
            },
        });
    }

    // ---- 管理員審核 ----

    [When("管理員 \"([^\"]*)\" 核准專案 \"([^\"]*)\"")]
    [When("管理員 \"([^\"]*)\" 直接核准已退件的專案 \"([^\"]*)\"")]
    [When("管理員 \"([^\"]*)\" 取消停權專案 \"([^\"]*)\"")]
    public Task When核准(string admin, string app) => this.SetStatusAsync(admin, app, "Active", null);

    [When("管理員 \"([^\"]*)\" 退件專案 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public Task When退件(string admin, string app, string reason) => this.SetStatusAsync(admin, app, "Rejected", reason);

    [When("管理員 \"([^\"]*)\" 停權專案 \"([^\"]*)\"，原因 \"([^\"]*)\"")]
    public Task When停權(string admin, string app, string reason) => this.SetStatusAsync(admin, app, "Suspended", reason);

    private DateTimeOffset? _lastReviewAt;

    private async Task SetStatusAsync(string admin, string app, string status, string? reason)
    {
        this._lastReviewAt = world.Time.GetUtcNow();
        string? reviewVersion = null;
        if (status is "Active" or "Rejected")
        {
            await world.SendAsync(world.AdminClient, HttpMethod.Get, $"/api/v1/admin/applications/{App(app).Id}", Dev(admin).Bearer);
            if (world.LastResponse.IsSuccessStatusCode && world.LastBody.Length > 0)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(world.LastBody);
                if (doc.RootElement.TryGetProperty("reviewVersion", out var prop))
                {
                    reviewVersion = prop.GetString();
                }
            }
        }

        await world.SendAsync(world.AdminClient, HttpMethod.Put, $"/api/v1/admin/applications/{App(app).Id}/status", Dev(admin).Bearer, json: new { status, reason, reviewVersion });
        if (status == "Active" && world.LastResponse.IsSuccessStatusCode)
        {
            await SeedDefaultApprovedFieldsAsync(App(app));
        }
    }

    private static async Task SeedDefaultApprovedFieldsAsync(AppInfo info)
    {
        var fields = new List<(string Field, string Purpose)>();
        if (info.Scopes.Contains("profile"))
        {
            fields.Add(("nickname", "顯示您的暱稱"));
        }

        if (info.Scopes.Contains("email"))
        {
            fields.Add(("email", "識別您的電子郵件地址"));
        }

        if (fields.Count == 0)
        {
            return;
        }

        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        foreach (var (field, purpose) in fields)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
                values (gen_random_uuid(), @appId, 'approved', @field, false, @purpose)
                on conflict (application_id, stage, field) do nothing
                """;
            cmd.Parameters.AddWithValue("appId", info.Id);
            cmd.Parameters.AddWithValue("field", field);
            cmd.Parameters.AddWithValue("purpose", purpose);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [Then("開發者 \"([^\"]*)\" 應收到專案 \"([^\"]*)\" 的核准通知信")]
    public async Task Then核准信(string dev, string app)
    {
        var mail = await world.WaitForEmailAsync(mail => mail.ToEmail == Dev(dev).Email && mail.Subject.StartsWith("【核准通知】") && mail.Subject.Contains(app));
        Assert.Contains(App(app).ClientId, mail.Body);
        AssertReviewTimestamp(mail.Body);
        Assert.Equal("Auth Platform 審查中心", mail.FromName);
    }

    [Then("開發者 \"([^\"]*)\" 應收到專案 \"([^\"]*)\" 的退件通知信，內含原因 \"([^\"]*)\"")]
    public async Task Then退件信(string dev, string app, string reason)
    {
        var mail = await world.WaitForEmailAsync(mail => mail.ToEmail == Dev(dev).Email && mail.Subject.StartsWith("【退件通知】") && mail.Subject.Contains(app));
        Assert.Contains(reason, mail.Body);
        AssertReviewTimestamp(mail.Body);
        Assert.Equal("Auth Platform 審查中心", mail.FromName);
    }

    private void AssertReviewTimestamp(string body)
    {
        var expected = this._lastReviewAt!.Value.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Contains($"審核時間：{expected}（台北時間）", body);
    }

    [When("會員 \"([^\"]*)\" 申請忘記密碼")]
    public Task When忘記密碼(string name) =>
        world.SendAsync(world.IdentityClient, HttpMethod.Post, "/api/v1/auth/forgot-password", json: new { email = world.People[name].Email });

    [Then("會員 \"([^\"]*)\" 收到的重設密碼信應使用系統預設寄件者名稱")]
    public async Task Then系統信寄件者(string name)
    {
        var mail = await world.WaitForEmailAsync(mail => mail.ToEmail == world.People[name].Email && mail.Subject == "重設您的密碼");
        Assert.True(mail.FromName is null or "1111 人力銀行", $"實際寄件者名稱 {mail.FromName}");
    }

    [When("會員 \"([^\"]*)\" 以 admin-web 走完授權碼流程並換票")]
    public async Task When以AdminWeb換票(string name)
    {
        var person = world.People[name];
        this._memberAdminToken = await world.FirstPartyTokenAsync(person, "admin-web", AdminRedirect, "openid profile email admin_api");
    }

    [When("以該 Access Token 呼叫管理員審核清單")]
    public Task When呼叫審核清單() =>
        world.SendAsync(world.AdminClient, HttpMethod.Get, "/api/v1/admin/applications", this._memberAdminToken);

    // ---- OAuth 設定與 Secret ----

    [When("開發者 \"([^\"]*)\" 設定專案 \"([^\"]*)\" 的 OAuth Client：類型 \"([^\"]*)\"，回呼網址 \"([^\"]*)\"，範疇 \"([^\"]*)\"")]
    public async Task When設定OAuth(string dev, string app, string type, string redirects, string scopes)
    {
        var info = App(app);
        var redirectUris = Split(redirects);
        var scopeList = Split(scopes);
        await world.SendAsync(world.DeveloperClient, HttpMethod.Put, $"/api/v1/applications/{info.Id}/oauth-client", Dev(dev).Bearer, json: new
        {
            clientType = type,
            redirectUris,
            postLogoutRedirectUris = Array.Empty<string>(),
            scopes = scopeList,
        });
        if (world.LastResponse.IsSuccessStatusCode)
        {
            info.RedirectUris = redirectUris;
            info.Scopes = scopeList;
        }
    }

    [When("開發者 \"([^\"]*)\" 修改專案 \"([^\"]*)\" 的 OAuth 設定")]
    public Task When修改OAuth(string dev, string app) =>
        this.When設定OAuth(dev, app, "Confidential", string.Join('、', App(app).RedirectUris), string.Join('、', App(app).Scopes));

    [When("開發者 \"([^\"]*)\" 取得專案 \"([^\"]*)\" 的 OAuth 設定")]
    public Task When取得OAuth(string dev, string app) =>
        world.SendAsync(world.DeveloperClient, HttpMethod.Get, $"/api/v1/applications/{App(app).Id}/oauth-client", Dev(dev).Bearer);

    [Then("回應的 Redirect URIs 應為 \"([^\"]*)\"")]
    public void ThenRedirectUris(string expected) =>
        Assert.Equal(Split(expected), world.Json().GetProperty("redirectUris").EnumerateArray().Select(item => item.GetString()!));

    [Then(@"回應的 Secret 清單應有 (\d+) 組")]
    public void ThenSecretCount(int count) => Assert.Equal(count, world.Json().GetProperty("secrets").GetArrayLength());

    [When("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 發行 Client Secret")]
    [When("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 輪替發行第二組 Client Secret")]
    [Given("開發者 \"([^\"]*)\" 為專案 \"([^\"]*)\" 輪替發行第二組 Client Secret")]
    [Given("開發者 \"([^\"]*)\" 已為專案 \"([^\"]*)\" 發行 Client Secret")]
    public async Task When發行Secret(string dev, string app)
    {
        var info = App(app);
        await world.SendAsync(world.DeveloperClient, HttpMethod.Post, $"/api/v1/applications/{info.Id}/oauth-client/secrets", Dev(dev).Bearer);
        if (world.LastResponse.StatusCode == System.Net.HttpStatusCode.Created)
        {
            var body = world.Json();
            info.Secrets.Add(new SecretInfo(body.GetProperty("id").GetGuid(), body.GetProperty("secret").GetString()!));
        }
    }

    [Then("回應應包含一次性顯示的 Secret 明文")]
    public void ThenSecretPlain() => Assert.False(string.IsNullOrEmpty(world.Json().GetProperty("secret").GetString()));

    [Then("資料庫中專案 \"([^\"]*)\" 的 Secret 只存雜湊")]
    public async Task Then只存雜湊(string app)
    {
        var info = App(app);
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select properties from openiddict_applications where client_id = @id";
        command.Parameters.AddWithValue("id", info.ClientId);
        var properties = (string)(await command.ExecuteScalarAsync())!;
        Assert.NotEmpty(info.Secrets);
        Assert.All(info.Secrets, secret => Assert.DoesNotContain(secret.Plain, properties));
        _ = JsonDocument.Parse(properties);
    }

    [When("開發者 \"([^\"]*)\" 作廢專案 \"([^\"]*)\" 的第一組 Secret")]
    public Task When作廢第一組(string dev, string app) =>
        world.SendAsync(world.DeveloperClient, HttpMethod.Delete,
            $"/api/v1/applications/{App(app).Id}/oauth-client/secrets/{App(app).Secrets[0].Id}", Dev(dev).Bearer);
}
