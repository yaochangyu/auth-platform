extern alias identity;

using System.Globalization;
using System.Security.Cryptography;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using AdminApi.Tests.Support;
using AuthShared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace AdminApi.Tests.Steps;

[Binding]
public class AdminSteps(AdminApiTestBase testBase)
{
    private const string ApplicationsUrl = "/api/v1/admin/applications";
    private const string AuditLogsUrl = "/api/v1/admin/audit-logs";

    private readonly Dictionary<string, (int Authorizations, int Tokens)> _oauthSeeds = [];
    private readonly Dictionary<string, Guid> _memberIdsByEmail = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string? ActorEmail, string? ActorAuthSource, string? TargetEmail, string? TargetAuthSource)> _expectedCombos = [];
    private readonly List<System.Text.Json.JsonElement> _actualComboItems = [];
    private string _auditProject = string.Empty;
    private string _missingTargetId = string.Empty;
    private int _oneItemCommandCount;
    private int _twentyItemsCommandCount;
    private bool _databaseRejected;

    // ---- 存取控制 ----

    [When("以 (.*) 查詢全平台應用程式")]
    public Task When以指定Token查詢(string tokenCase)
    {
        // 唯一不符的只有該列所述條件：sub 與 sid 都是資料庫中啟用的管理員與其有效 Session。
        var sid = testBase.SeedAdministrator("Root");
        var memberId = testBase.MemberId("Root").ToString();
        var token = tokenCase switch
        {
            "未帶 Access Token" => null,
            "偽造的 Access Token" => "forged.access.token",
            "已過期的 Access Token" => TestJwtIssuer.Create(memberId, lifetime: TimeSpan.FromMinutes(-10)),
            "使用未知金鑰簽署的 Access Token" => TestJwtIssuer.Create(memberId, signingKey: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" }),
            "一般會員（role 為 member）的 Access Token" => TestJwtIssuer.Create(memberId, role: "member", sessionId: sid),
            "員工（role 為 employee）的 Access Token" => TestJwtIssuer.Create(memberId, role: "employee", sessionId: sid),
            "沒有 role 的 Access Token" => TestJwtIssuer.Create(memberId, role: null, sessionId: sid),
            "有 admin 角色但缺少 admin_api 範疇的 Access Token" => TestJwtIssuer.Create(memberId, scope: "openid profile", sessionId: sid),
            "sub 不是有效會員識別碼的 Access Token" => TestJwtIssuer.Create("not-a-member-id", sessionId: sid),
            "沒有 sid 的管理員 Access Token" => TestJwtIssuer.Create(memberId),
            _ => throw new ArgumentOutOfRangeException(nameof(tokenCase), tokenCase, "未知的 Token 情況"),
        };
        return testBase.SendAsync(HttpMethod.Get, ApplicationsUrl, token);
    }

    [When("一般會員 \"([^\"]*)\" 嘗試(查詢應用程式|查看應用程式詳情|停用應用程式|查詢稽核紀錄)")]
    public Task When一般會員嘗試(string member, string action)
    {
        var token = TestJwtIssuer.Create(testBase.MemberId(member).ToString(), role: "member");
        return this.AttemptAsync(token, action, Guid.NewGuid());
    }

    private Task AttemptAsync(string token, string action, Guid id) => action switch
    {
        "查詢應用程式" => testBase.SendAsync(HttpMethod.Get, ApplicationsUrl, token),
        "查看應用程式詳情" => testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{id}", token),
        "停用應用程式" => testBase.SendAsync(HttpMethod.Put, $"{ApplicationsUrl}/{id}/status", token, new { status = "Suspended", reason = "入侵" }),
        _ => testBase.SendAsync(HttpMethod.Get, AuditLogsUrl, token),
    };

    [Given("^\"([^\"]*)\" 是已啟用 (Authenticator|Email 驗證碼) 的超級管理員$")]
    public void Given超級管理員(string name, string factor)
    {
        testBase.SeedAdministrator(name, "super_admin");
        testBase.SeedSecondFactor(name, factor == "Email 驗證碼");
    }

    [Given("^\"([^\"]*)\" 是尚未啟用二階段驗證的超級管理員$")]
    public void Given未啟用的超級管理員(string name) => testBase.SeedAdministrator(name, "super_admin");

    [Given("^超級管理員 \"([^\"]*)\" 的第二因子已從資料庫移除$")]
    public void Given移除第二因子(string name) => testBase.RemoveSecondFactors(name);

    [When("^超級管理員 \"([^\"]*)\" 嘗試(查詢應用程式|查看應用程式詳情|停用應用程式|查詢稽核紀錄)$")]
    public Task When超級管理員嘗試(string name, string action) =>
        this.AttemptAsync(testBase.AdminToken(name), action, testBase.Applications["Shop"].Id);

    [Given("管理員 \"([^\"]*)\" (已被撤銷|已被停權|的會員資料不存在|的 Session 已撤銷|已被撤銷 Session 後又重新指派)")]
    public void Given管理員異動(string admin, string change) => testBase.ChangeAdministrator(admin, change);

    [Then("^專案 \"([^\"]*)\" 的狀態仍為 \"([^\"]*)\"$")]
    public async Task Then狀態仍為(string project, string status)
    {
        await testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{testBase.Applications[project].Id}", testBase.AdminToken("Root"));
        Assert.Equal(status, testBase.LastBody.GetProperty("status").GetString());
    }

    // ---- 情境資料 ----

    [Given("平台上有應用專案 \"([^\"]*)\"，擁有者 \"([^\"]*)\"，狀態 \"([^\"]*)\"")]
    public async Task Given有專案(string name, string owner, string status)
    {
        testBase.EnsureMember(owner, identity::IdentityApi.Entities.MemberStatus.Active);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        var application = new ManagedApplication
        {
            Id = Guid.NewGuid(),
            OwnerMemberId = testBase.MemberId(owner),
            ClientId = Guid.NewGuid().ToString("N"),
            Name = name,
            Description = "測試用簡介",
            ContactEmail = "dev@example.com",
            Purpose = "串接平台登入與個人資料讀取",
            OrganizationName = "測試研發團隊",
            Status = Enum.Parse<ApplicationStatus>(status),
            CreatedAt = now,
            UpdatedAt = now,
        };
        dbContext.Applications.Add(application);
        await dbContext.SaveChangesAsync();
        testBase.Applications[name] = (application.Id, application.ClientId);
    }

    [Given("專案 \"([^\"]*)\" 有 (\\d+) 把有效的 API Key")]
    public async Task Given有ApiKey(string project, int count)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        for (var i = 0; i < count; i++)
        {
            dbContext.ApiKeys.Add(new ManagedApiKey { Id = Guid.NewGuid(), ApplicationId = testBase.Applications[project].Id });
        }

        await dbContext.SaveChangesAsync();
    }

    [Given("專案 \"([^\"]*)\" 已建立 OAuth Client，並有 (\\d+) 筆授權與 (\\d+) 個 Token")]
    public async Task Given有OAuthClient(string project, int authorizationCount, int tokenCount)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        var client = await clients.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = testBase.Applications[project].ClientId,
            DisplayName = project,
            ClientType = ClientTypes.Public,
            ConsentType = ConsentTypes.Explicit,
            Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.GrantTypes.AuthorizationCode, Permissions.ResponseTypes.Code },
        });
        var clientId = (await clients.GetIdAsync(client))!;
        var now = testBase.Factory.TimeProvider.GetUtcNow();

        for (var i = 0; i < authorizationCount; i++)
        {
            await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = clientId,
                Subject = Guid.NewGuid().ToString(),
                Status = Statuses.Valid,
                Type = AuthorizationTypes.Permanent,
                CreationDate = now,
            });
        }

        for (var i = 0; i < tokenCount; i++)
        {
            await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = clientId,
                Subject = Guid.NewGuid().ToString(),
                Status = Statuses.Valid,
                Type = TokenTypeHints.RefreshToken,
                CreationDate = now,
                ExpirationDate = now.AddDays(30),
            });
        }

        this._oauthSeeds[project] = (authorizationCount, tokenCount);
    }

    [Given("專案 \"([^\"]*)\" 已建立 OAuth Client，且類型為 \"([^\"]*)\"")]
    public async Task Given已建立OAuthClient且類型為(string project, string clientType)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clientId = testBase.Applications[project].ClientId;
        var existing = await applications.FindByClientIdAsync(clientId);
        var type = clientType == "Public" ? ClientTypes.Public : ClientTypes.Confidential;
        if (existing is not null)
        {
            var descriptor = new OpenIddictApplicationDescriptor();
            await applications.PopulateAsync(descriptor, existing);
            descriptor.ClientType = type;
            await applications.UpdateAsync(existing, descriptor);
        }
        else
        {
            await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                DisplayName = project,
                ClientType = type,
            });
        }
    }

    [Given("專案 \"([^\"]*)\" 已建立待審核 OAuth Client，Redirect URI \"([^\"]*)\"、範疇 \"([^\"]*)\"")]
    public async Task Given已建立待審核OAuthClient(string project, string redirectUri, string scopes)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clientId = testBase.Applications[project].ClientId;
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = project,
            ClientType = ClientTypes.Confidential,
            ClientSecret = "placeholder-secret-for-test",
            ConsentType = ConsentTypes.Explicit,
            RedirectUris = { new Uri(redirectUri) },
            Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token },
        };
        foreach (var s in scopes.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            descriptor.Permissions.Add(Permissions.Prefixes.Scope + s);
        }

        descriptor.Properties[ClientProperties.PendingApproval] = System.Text.Json.JsonSerializer.SerializeToElement(true);
        await applications.CreateAsync(descriptor);
    }

    // ---- 操作 ----

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢全平台應用程式$")]
    public Task When超級查詢全平台(string admin) => this.When查詢全平台(admin, string.Empty);

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢全平台應用程式，狀態篩選 \"([^\"]*)\"$")]
    public Task When查詢全平台(string admin, string status) =>
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}?pageSize=100{(status.Length == 0 ? "" : $"&status={status}")}", testBase.AdminToken(admin));

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢全平台應用程式，每頁 (\\d+) 筆、第 (\\d+) 頁$")]
    public Task When查詢全平台分頁(string admin, int pageSize, int page) =>
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}?pageSize={pageSize}&page={page}", testBase.AdminToken(admin));

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查看專案 \"([^\"]*)\" 的詳情$")]
    public Task When查看詳情(string admin, string project) =>
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{testBase.Applications[project].Id}", testBase.AdminToken(admin));

    [When("管理員 \"([^\"]*)\" 查看不存在的應用程式")]
    public Task When查看不存在(string admin) =>
        testBase.SendAsync(HttpMethod.Get, $"{ApplicationsUrl}/{Guid.NewGuid()}", testBase.AdminToken(admin));

    [When("^(?:超級)?管理員 \"([^\"]*)\" 將專案 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public async Task When變更狀態(string admin, string project, string status, string reason)
    {
        var reviewVersion = status is "Active" or "Rejected"
            ? await testBase.TryGetReviewVersionAsync(admin, project)
            : null;
        await testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status",
            testBase.AdminToken(admin),
            new { status, reason = reason.Length == 0 ? null : reason, reviewVersion });
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 送出版本為 \"([^\"]*)\" 的狀態變更請求給專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When送出指定版本的狀態變更請求(string admin, string version, string project, string status, string reason)
    {
        var url = $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status";
        var token = testBase.AdminToken(admin);
        var reasonVal = reason.Length == 0 ? null : reason;
        return version == "<省略>"
            ? testBase.SendAsync(HttpMethod.Put, url, token, new { status, reason = reasonVal })
            : testBase.SendAsync(HttpMethod.Put, url, token, new { status, reason = reasonVal, reviewVersion = version });
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 送出未帶版本的狀態變更請求給專案 \"([^\"]*)\"，狀態 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When送出未帶版本的狀態變更請求(string admin, string project, string status, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status",
            testBase.AdminToken(admin),
            new { status, reason = reason.Length == 0 ? null : reason });

    [When("^(?:超級)?管理員 \"([^\"]*)\" 使用(?:先前)?記錄的版本將專案 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When使用記錄版本變更狀態(string admin, string project, string status, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status",
            testBase.AdminToken(admin),
            new { status, reason = reason.Length == 0 ? null : reason, reviewVersion = testBase.RecordedReviewVersion });

    [Then("記錄詳情的版本識別")]
    public void Then記錄詳情的版本識別()
    {
        Assert.True(
            testBase.LastBody.TryGetProperty("reviewVersion", out var prop) && !string.IsNullOrWhiteSpace(prop.GetString()),
            "詳情回應應包含非空的 reviewVersion");
        testBase.RecordedReviewVersion = prop.GetString();
    }

    [Then("詳情的版本識別應與先前記錄的版本不同")]
    public void Then詳情版本應不同()
    {
        Assert.True(
            testBase.LastBody.TryGetProperty("reviewVersion", out var prop) && !string.IsNullOrWhiteSpace(prop.GetString()),
            "詳情回應應包含非空的 reviewVersion");
        var current = prop.GetString();
        Assert.NotEqual(testBase.RecordedReviewVersion, current);
    }

    [When("開發者重送專案 \"([^\"]*)\" 的申請內容，申請用途改為 \"([^\"]*)\"")]
    [Given("開發者重送專案 \"([^\"]*)\" 的申請內容，申請用途改為 \"([^\"]*)\"")]
    public async Task When開發者重送申請內容(string project, string newPurpose)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        await dbContext.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Purpose, newPurpose)
                .SetProperty(a => a.Status, ApplicationStatus.PendingReview)
                .SetProperty(a => a.ReviewComment, (string?)null)
                .SetProperty(a => a.UpdatedAt, now));
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 送出未帶 status 的狀態變更請求給專案 \"([^\"]*)\"，原因 \"([^\"]*)\"$")]
    public Task When送出未帶Status的狀態變更請求(string admin, string project, string reason) =>
        testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status",
            testBase.AdminToken(admin),
            new { reason = reason.Length == 0 ? null : reason });

    [When("^(?:超級)?管理員 \"([^\"]*)\" 經由反向代理將專案 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"，原因 \"([^\"]*)\"，客戶端 IP 為 \"([^\"]*)\"$")]
    public async Task When經由代理變更狀態(string admin, string project, string status, string reason, string clientIp)
    {
        var reviewVersion = status is "Active" or "Rejected"
            ? await testBase.TryGetReviewVersionAsync(admin, project)
            : null;
        await testBase.SendAsync(
            HttpMethod.Put,
            $"{ApplicationsUrl}/{testBase.Applications[project].Id}/status",
            testBase.AdminToken(admin),
            new { status, reason = reason.Length == 0 ? null : reason, reviewVersion },
            new Dictionary<string, string> { ["X-Forwarded-For"] = clientIp });
    }

    [Given("管理員 \"([^\"]*)\" 已將專案 \"([^\"]*)\" 停用")]
    public async Task Given已停用(string admin, string project)
    {
        this._auditProject = project;
        await this.When變更狀態(admin, project, "Suspended", "測試用停用");
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("管理員 \"([^\"]*)\" 已將專案 \"([^\"]*)\" 取消停用")]
    public async Task Given已取消停用(string admin, string project)
    {
        await this.When變更狀態(admin, project, "Active", "測試用取消停用");
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的稽核紀錄$")]
    public Task When查詢稽核(string admin, string project) => this.QueryAuditAsync(admin, project, string.Empty);

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的稽核紀錄，動作 \"([^\"]*)\"$")]
    public Task When查詢稽核依動作(string admin, string project, string action) => this.QueryAuditAsync(admin, project, $"&action={action}");

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢專案 \"([^\"]*)\" 的稽核紀錄，每頁 (\\d+) 筆、第 (\\d+) 頁$")]
    public Task When查詢稽核分頁(string admin, string project, int pageSize, int page) => this.QueryAuditAsync(admin, project, $"&pageSize={pageSize}&page={page}");

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢操作人為 \"([^\"]*)\" 的稽核紀錄$")]
    public Task When依操作人查詢(string admin, string actor) =>
        testBase.SendAsync(HttpMethod.Get, $"{AuditLogsUrl}?actorMemberId={testBase.MemberId(actor)}", testBase.AdminToken(admin));

    [When("直接對資料庫執行 (\\w+)")]
    public async Task When直接操作資料庫(string operation)
    {
        var sql = operation switch
        {
            "UPDATE" => "update audit_logs set action = 'tampered'",
            "DELETE" => "delete from audit_logs",
            _ => "truncate table audit_logs",
        };

        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        try
        {
            await command.ExecuteNonQueryAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RestrictViolation)
        {
            this._databaseRejected = true;
        }
    }

    // ---- 驗證：應用程式 ----

    [Then("清單應包含專案 \"([^\"]*)\"")]
    public void Then清單包含(string projects) => Assert.All(projects.Split('、'), project => Assert.Contains(testBase.Applications[project].Id, ListedIds()));

    [Then("清單應包含專案 \"([^\"]*)\" 且不包含專案 \"([^\"]*)\"")]
    public void Then清單包含且不包含(string included, string excluded)
    {
        Assert.Contains(testBase.Applications[included].Id, ListedIds());
        Assert.DoesNotContain(testBase.Applications[excluded].Id, ListedIds());
        Assert.All(testBase.LastBody.GetProperty("items").EnumerateArray(), item => Assert.Equal("PendingReview", item.GetProperty("status").GetString()));
    }

    [Then("詳情的擁有者應為 \"([^\"]*)\"")]
    public void Then擁有者(string owner) => Assert.Equal(testBase.MemberId(owner), testBase.LastBody.GetProperty("ownerMemberId").GetGuid());

    [Then("詳情的客戶端類型應為 \"([^\"]*)\"")]
    public void Then客戶端類型(string expectedType) =>
        Assert.Equal(expectedType, testBase.LastBody.GetProperty("clientType").GetString());

    [Then("詳情應包含申請用途 \"([^\"]*)\"、團隊 \"([^\"]*)\"、Redirect URI \"([^\"]*)\"、範疇 \"([^\"]*)\"")]
    public void Then詳情申請欄位(string purpose, string org, string redirectUri, string scopes)
    {
        Assert.Equal(purpose, testBase.LastBody.GetProperty("purpose").GetString());
        Assert.Equal(org, testBase.LastBody.GetProperty("organizationName").GetString());
        Assert.Contains(redirectUri, testBase.LastBody.GetProperty("redirectUris").EnumerateArray().Select(e => e.GetString()));
        var actualScopes = testBase.LastBody.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()!).Order();
        Assert.Equal(scopes.Split('、').Order(), actualScopes);
    }

    [Then("回應的專案狀態應為 \"([^\"]*)\"")]
    public void Then專案狀態(string status) =>
        Assert.Equal(status, testBase.LastBody.GetProperty("application").GetProperty("status").GetString());

    [Then("回應的專案審核備註應為 \"([^\"]*)\"")]
    public void Then審核備註(string comment) =>
        Assert.Equal(comment, testBase.LastBody.GetProperty("application").GetProperty("reviewComment").GetString());

    [Then("專案 \"([^\"]*)\" 的 OAuth Client 應仍標記為待審核")]
    public async Task ThenClient待審核(string project) => Assert.True(await this.IsClientPendingApprovalAsync(project));

    [Then("專案 \"([^\"]*)\" 的 OAuth Client 不應標記為待審核")]
    public async Task ThenClient非待審核(string project) => Assert.False(await this.IsClientPendingApprovalAsync(project));

    // 審核通知信改寫入 outbox_messages，由 identity-api 的 EmailDispatchWorker 寄送（ADR 0003）。
    [Then("應寄出 (核准|退件) 通知信給 \"([^\"]*)\"，主旨應用為 \"([^\"]*)\"，內容包含 \"([^\"]*)\"")]
    public void Then應寄出通知信(string kind, string toEmail, string appName, string expectedText)
    {
        var message = Assert.Single(testBase.OutboxMessages());
        Assert.Equal(toEmail, message.ToEmail);
        Assert.StartsWith($"【{kind}通知】", message.Subject);
        Assert.Contains(appName, message.Subject);
        Assert.Contains(expectedText, message.Body);
        if (kind == "核准")
        {
            Assert.Contains(testBase.Applications[appName].ClientId, message.Body);
        }

        // 待寄狀態：worker 只撿 processed_at 為空且次數未達 max_retries 的列。
        Assert.Null(message.ProcessedAt);
        Assert.Equal(0, message.RetryCount);
        Assert.Equal(0, message.AttemptCount);
        Assert.Contains("https://developer.test/apps", message.Body);
        Assert.Equal("Auth Platform 審查中心", message.FromName);
    }

    [Given("測試時鐘設定為 UTC \"([^\"]*)\"")]
    public void Given測試時鐘設定為Utc(string isoUtc)
    {
        var target = DateTimeOffset.Parse(isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        var subSecondOffset = testBase.Factory.TimeProvider.GetUtcNow().Ticks % TimeSpan.TicksPerSecond;
        testBase.Factory.TimeProvider.SetUtcNow(target.AddTicks(subSecondOffset));
    }

    [Then("通知信內容應包含審核時間")]
    public void Then通知信包含審核時間()
    {
        var message = Assert.Single(testBase.OutboxMessages());
        var reviewedAt = testBase.LastBody.GetProperty("application").GetProperty("reviewedAt").GetDateTimeOffset();
        Assert.Equal(message.CreatedAt, reviewedAt);
        var expected = reviewedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Contains($"審核時間：{expected}（台北時間）", message.Body);
    }

    [Then("通知信內容應包含 \"([^\"]*)\"")]
    public void Then通知信內容應包含(string expected)
    {
        var message = Assert.Single(testBase.OutboxMessages());
        Assert.Contains(expected, message.Body);
    }

    [Then("通知信內容不應包含 \"([^\"]*)\"")]
    public void Then通知信內容不應包含(string unexpected)
    {
        var message = Assert.Single(testBase.OutboxMessages());
        Assert.DoesNotContain(unexpected, message.Body);
    }

    [Then("不應寄出任何審核通知信")]
    public void Then不寄通知信() => Assert.Empty(testBase.OutboxMessages());

    // ---- 驗證：斷路器 ----

    [Then("斷路器回報作廢 (\\d+) 把 API Key、(\\d+) 筆授權、(\\d+) 個 Token")]
    public void Then斷路器回報(int keys, int authorizations, int tokens)
    {
        var breaker = testBase.LastBody.GetProperty("circuitBreaker");
        Assert.Equal(keys, breaker.GetProperty("revokedApiKeys").GetInt32());
        Assert.Equal(authorizations, breaker.GetProperty("revokedAuthorizations").GetInt32());
        Assert.Equal(tokens, breaker.GetProperty("revokedTokens").GetInt32());
    }

    [Then("專案 \"([^\"]*)\" 的所有 API Key 都已撤銷")]
    public async Task Then所有ApiKey已撤銷(string project)
    {
        var keys = await this.LoadApiKeysAsync(project);
        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.NotNull(key.RevokedAt));
    }

    [Then("專案 \"([^\"]*)\" 的所有授權與 Token 都已撤銷")]
    public async Task Then所有授權與Token已撤銷(string project)
    {
        var (authorizations, tokens) = await this.LoadOAuthStatusesAsync(project);
        Assert.Equal(this._oauthSeeds[project].Authorizations, authorizations.Count);
        Assert.Equal(this._oauthSeeds[project].Tokens, tokens.Count);
        Assert.All(authorizations.Concat(tokens), status => Assert.Equal(Statuses.Revoked, status));
    }

    [Then("專案 \"([^\"]*)\" 的 API Key、授權與 Token 都仍然有效")]
    public async Task Then仍然有效(string project)
    {
        var keys = await this.LoadApiKeysAsync(project);
        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.Null(key.RevokedAt));

        var (authorizations, tokens) = await this.LoadOAuthStatusesAsync(project);
        Assert.NotEmpty(authorizations.Concat(tokens));
        Assert.All(authorizations.Concat(tokens), status => Assert.Equal(Statuses.Valid, status));
    }

    [Then("專案 \"([^\"]*)\" 的 OAuth Client 已被標記為停用")]
    public async Task ThenClient已停用(string project) => Assert.True(await this.IsClientSuspendedAsync(project));

    [Then("專案 \"([^\"]*)\" 的 OAuth Client 未被標記為停用")]
    public async Task ThenClient未停用(string project) => Assert.False(await this.IsClientSuspendedAsync(project));

    // ---- 驗證：稽核紀錄 ----

    [Then("稽核紀錄應有 (\\d+) 筆")]
    public void Then稽核筆數(int count) => Assert.Equal(count, testBase.LastBody.GetProperty("total").GetInt32());

    [Then("回應的總筆數應為 (\\d+)")]
    public void Then總筆數(int total) => Assert.Equal(total, testBase.LastBody.GetProperty("total").GetInt32());

    [Then("目前頁面應有 (\\d+) 筆稽核紀錄")]
    public void Then頁面筆數(int count) => Assert.Equal(count, testBase.LastBody.GetProperty("items").GetArrayLength());

    [Then("全平台應用程式清單目前頁面應有 (\\d+) 筆")]
    public void Then全平台頁面筆數(int count) => Assert.Equal(count, testBase.LastBody.GetProperty("items").GetArrayLength());

    [Then("回應的總筆數應至少為 (\\d+)")]
    public void Then總筆數至少(int minTotal) => Assert.True(testBase.LastBody.GetProperty("total").GetInt32() >= minTotal);

    [Then("回應的分頁資訊應為每頁 (\\d+) 筆、第 (\\d+) 頁")]
    public void Then分頁資訊(int pageSize, int page)
    {
        Assert.Equal(pageSize, testBase.LastBody.GetProperty("pageSize").GetInt32());
        Assert.Equal(page, testBase.LastBody.GetProperty("page").GetInt32());
    }

    [Then("最新一筆稽核紀錄的操作人應為管理員 \"([^\"]*)\"")]
    public void Then操作人(string admin) => Assert.Equal(testBase.MemberId(admin), Latest().GetProperty("actorMemberId").GetGuid());

    [Then("所有稽核紀錄的操作人都應為管理員 \"([^\"]*)\"")]
    public void Then所有操作人(string admin)
    {
        Assert.NotEmpty(testBase.LastBody.GetProperty("items").EnumerateArray());
        Assert.All(testBase.LastBody.GetProperty("items").EnumerateArray(), item => Assert.Equal(testBase.MemberId(admin), item.GetProperty("actorMemberId").GetGuid()));
    }

    [Then("最新一筆稽核紀錄的動作應為 \"([^\"]*)\"，目標為該專案")]
    public void Then動作與目標(string action)
    {
        Assert.Equal(action, Latest().GetProperty("action").GetString());
        Assert.Equal("application", Latest().GetProperty("targetType").GetString());
        Assert.Equal(testBase.Applications[this._auditProject].Id.ToString(), Latest().GetProperty("targetId").GetString());
    }

    [Then("最新一筆稽核紀錄的客戶端 IP 應為 \"([^\"]*)\"")]
    public void ThenIp(string ip) => Assert.Equal(ip, Latest().GetProperty("clientIp").GetString());

    [Then("最新一筆稽核紀錄的變更前後狀態應為 \"([^\"]*)\" 與 \"([^\"]*)\"")]
    public void Then前後狀態(string before, string after)
    {
        Assert.Equal(before, Latest().GetProperty("before").GetProperty("status").GetString());
        Assert.Equal(after, Latest().GetProperty("after").GetProperty("status").GetString());
    }

    [Then("最新一筆稽核紀錄的補充資訊應包含原因 \"([^\"]*)\"")]
    public void Then補充資訊(string reason)
    {
        Assert.Equal(reason, Latest().GetProperty("details").GetProperty("reason").GetString());
        Assert.Equal(testBase.Applications[this._auditProject].ClientId, Latest().GetProperty("details").GetProperty("clientId").GetString());
    }

    [Then("資料庫應拒絕該操作")]
    public void Then資料庫拒絕() => Assert.True(this._databaseRejected, "資料庫應以 restrict_violation 拒絕對 audit_logs 的修改");

    [Given("平台上有一般會員 \"([^\"]*)\"（Email \"([^\"]*)\"，帳號類型 \"([^\"]*)\"）與員工會員 \"([^\"]*)\"（Email \"([^\"]*)\"，帳號類型 \"([^\"]*)\"）")]
    public void Given兩位會員(string name1, string email1, string authSource1, string name2, string email2, string authSource2)
    {
        testBase.SeedMember(name1, email1, authSource1);
        testBase.SeedMember(name2, email2, authSource2);
        this._memberIdsByEmail[email1] = testBase.MemberId(name1);
        this._memberIdsByEmail[email2] = testBase.MemberId(name2);
    }

    [Given("平台上有一般會員 \"([^\"]*)\"（Email \"([^\"]*)\"，帳號類型 \"([^\"]*)\"）")]
    public void Given一位會員(string name, string email, string authSource)
    {
        testBase.SeedMember(name, email, authSource);
        this._memberIdsByEmail[email] = testBase.MemberId(name);
    }

    [Given("資料庫已有操作人 \"([^\"]*)\" 對會員 \"([^\"]*)\" 的 \"([^\"]*)\" 稽核紀錄")]
    public async Task Given會員稽核紀錄(string actor, string target, string action)
    {
        testBase.SeedAdministrator(actor);
        await this.InsertAuditLogAsync(testBase.MemberId(actor), "198.51.100.1", action, "member", testBase.MemberId(target).ToString("D"));
    }

    [Given("資料庫已有系統操作對不存在會員的 \"([^\"]*)\" 稽核紀錄")]
    public Task Given系統對不存在會員稽核紀錄(string action)
    {
        this._missingTargetId = Guid.NewGuid().ToString("D");
        return this.InsertAuditLogAsync(Guid.Empty, "system", action, "member", this._missingTargetId);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢所有稽核紀錄$")]
    public Task When查詢所有稽核(string admin) =>
        testBase.SendAsync(HttpMethod.Get, AuditLogsUrl, testBase.AdminToken(admin));

    [Then("動作為 \"([^\"]*)\" 的稽核紀錄應包含操作人 \"([^\"]*)\" 的 Email 與帳號類型 \"([^\"]*)\"，且目標 Email 與目標帳號類型為空")]
    public void Then稽核紀錄操作人含類型且目標為空(string action, string actor, string actorAuthSource)
    {
        var item = this.FindAuditItem(action, testBase.Applications[this._auditProject].Id.ToString());
        var expectedActorEmail = $"{testBase.MemberId(actor):N}@admin.test";
        Assert.True(item.TryGetProperty("actorEmail", out var actorEmailProp), "回應缺少 actorEmail 欄位");
        Assert.Equal(expectedActorEmail, actorEmailProp.GetString());
        Assert.True(item.TryGetProperty("actorAuthSource", out var actorAuthProp), "回應缺少 actorAuthSource 欄位");
        Assert.Equal(actorAuthSource, actorAuthProp.GetString());
        Assert.True(item.TryGetProperty("targetEmail", out var targetEmailProp), "回應缺少 targetEmail 欄位");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, targetEmailProp.ValueKind);
        Assert.True(item.TryGetProperty("targetAuthSource", out var targetAuthProp), "回應缺少 targetAuthSource 欄位");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, targetAuthProp.ValueKind);
    }

    [Then("動作為 \"([^\"]*)\" 的稽核紀錄應包含操作人 \"([^\"]*)\" 的 Email 與帳號類型 \"([^\"]*)\"，且目標 Email 為 \"([^\"]*)\"、目標帳號類型為 \"([^\"]*)\"")]
    public void Then稽核紀錄操作人與目標皆含類型(string action, string actor, string actorAuthSource, string targetEmail, string targetAuthSource)
    {
        var item = this.FindAuditItem(action, this._memberIdsByEmail[targetEmail].ToString("D"));
        var expectedActorEmail = $"{testBase.MemberId(actor):N}@admin.test";
        Assert.True(item.TryGetProperty("actorEmail", out var actorEmailProp), "回應缺少 actorEmail 欄位");
        Assert.Equal(expectedActorEmail, actorEmailProp.GetString());
        Assert.True(item.TryGetProperty("actorAuthSource", out var actorAuthProp), "回應缺少 actorAuthSource 欄位");
        Assert.Equal(actorAuthSource, actorAuthProp.GetString());
        Assert.True(item.TryGetProperty("targetEmail", out var targetEmailProp), "回應缺少 targetEmail 欄位");
        Assert.Equal(targetEmail, targetEmailProp.GetString());
        Assert.True(item.TryGetProperty("targetAuthSource", out var targetAuthProp), "回應缺少 targetAuthSource 欄位");
        Assert.Equal(targetAuthSource, targetAuthProp.GetString());
    }

    [Then("動作為 \"([^\"]*)\" 的稽核紀錄操作人 Email、操作人帳號類型、目標 Email 與目標帳號類型皆應為空")]
    public void Then稽核紀錄查無會員皆為空(string action)
    {
        var item = this.FindAuditItem(action, this._missingTargetId);
        foreach (var field in new[] { "actorEmail", "actorAuthSource", "targetEmail", "targetAuthSource" })
        {
            Assert.True(item.TryGetProperty(field, out var prop), $"回應缺少 {field} 欄位");
            Assert.Equal(System.Text.Json.JsonValueKind.Null, prop.ValueKind);
        }
    }

    [When("寫入並逐筆查詢操作人與目標的各種組合")]
    public async Task When寫入並逐筆查詢各種組合()
    {
        var bobId = testBase.MemberId("BobInd");
        var eveId = testBase.MemberId("EveInd");
        var missingMemberId = Guid.NewGuid();
        const string bobEmail = "bob-ind@1111.com.tw";
        const string eveEmail = "eve-ind@1111.com.tw";

        var cases = new (Guid ActorId, string TargetType, string TargetId, (string? ActorEmail, string? ActorAuthSource, string? TargetEmail, string? TargetAuthSource) Expected)[]
        {
            (eveId, "member", bobId.ToString("D"), (eveEmail, "ldap", bobEmail, "database")),
            (Guid.Empty, "member", eveId.ToString("D"), (null, null, eveEmail, "ldap")),
            (eveId, "member", missingMemberId.ToString("D"), (eveEmail, "ldap", null, null)),
            (eveId, "application", bobId.ToString("D"), (eveEmail, "ldap", null, null)),
        };

        var adminToken = testBase.AdminToken("Root");
        foreach (var (actorId, targetType, targetId, expected) in cases)
        {
            var action = $"t{Guid.NewGuid():N}"[..20];
            await this.InsertAuditLogAsync(actorId, "system", action, targetType, targetId);
            await testBase.SendAsync(HttpMethod.Get, $"{AuditLogsUrl}?action={action}", adminToken);
            Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
            this._actualComboItems.Add(testBase.LastBody.GetProperty("items")[0].Clone());
            this._expectedCombos.Add(expected);
        }
    }

    [Then("各組合的 Email 與帳號類型皆正確")]
    public void Then各組合欄位正確()
    {
        foreach (var (item, expected) in this._actualComboItems.Zip(this._expectedCombos))
        {
            Assert.Equal(
                expected,
                (
                    item.GetProperty("actorEmail").GetString(),
                    item.GetProperty("actorAuthSource").GetString(),
                    item.GetProperty("targetEmail").GetString(),
                    item.GetProperty("targetAuthSource").GetString()));
        }
    }

    [When("分別查詢 1 筆與 20 筆不同操作人與目標會員的稽核紀錄")]
    public async Task When分別查詢不同筆數並計算資料庫指令數()
    {
        var action = $"t{Guid.NewGuid():N}"[..20];
        var token = testBase.AdminToken("Root");
        for (var i = 0; i < 20; i++)
        {
            var actorKey = $"BatchActor{i}";
            var targetKey = $"BatchTarget{i}";
            testBase.SeedMember(actorKey, $"{Guid.NewGuid():N}@q.test", "database");
            testBase.SeedMember(targetKey, $"{Guid.NewGuid():N}@q.test", "database");
            await this.InsertAuditLogAsync(testBase.MemberId(actorKey), "system", action, "member", testBase.MemberId(targetKey).ToString("D"));
        }

        async Task<int> QueryAndCountAsync(int pageSize)
        {
            testBase.Factory.Commands.Reset();
            await testBase.SendAsync(HttpMethod.Get, $"{AuditLogsUrl}?action={action}&pageSize={pageSize}", token);
            Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
            Assert.Equal(pageSize, testBase.LastBody.GetProperty("items").GetArrayLength());
            return testBase.Factory.Commands.Count;
        }

        await QueryAndCountAsync(1);
        this._oneItemCommandCount = await QueryAndCountAsync(1);
        this._twentyItemsCommandCount = await QueryAndCountAsync(20);
    }

    [Then("兩次查詢的資料庫指令數應相同")]
    public void Then兩次查詢資料庫指令數相同()
    {
        Assert.True(this._oneItemCommandCount > 0);
        Assert.Equal(this._oneItemCommandCount, this._twentyItemsCommandCount);
    }

    // ---- 輔助 ----

    private async Task InsertAuditLogAsync(Guid actorMemberId, string clientIp, string action, string targetType, string targetId)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        dbContext.AuditLogs.Add(new AuditLog
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActorMemberId = actorMemberId,
            ClientIp = clientIp,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
        });
        await dbContext.SaveChangesAsync();
    }

    private System.Text.Json.JsonElement FindAuditItem(string action, string targetId) =>
        Assert.Single(
            testBase.LastBody.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("action").GetString() == action
                && item.GetProperty("targetId").GetString() == targetId);

    private Task QueryAuditAsync(string admin, string project, string extraQuery)
    {
        this._auditProject = project;
        return testBase.SendAsync(
            HttpMethod.Get, $"{AuditLogsUrl}?targetId={testBase.Applications[project].Id}{extraQuery}", testBase.AdminToken(admin));
    }

    private System.Text.Json.JsonElement Latest() => testBase.LastBody.GetProperty("items")[0];

    private List<Guid> ListedIds() =>
        [.. testBase.LastBody.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    [Given("專案 \"([^\"]*)\" 已建立完整待審核 OAuth Client，Redirect URI \"([^\"]*)\"、Post-Logout URI \"([^\"]*)\"、範疇 \"([^\"]*)\"")]
    public async Task Given已建立完整待審核OAuthClient(string project, string redirectUris, string postLogoutUris, string scopes)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        var clientId = testBase.Applications[project].ClientId;

        await dbContext.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.LogoUrl, "https://example.com/logo.png")
                .SetProperty(a => a.HomepageUrl, "https://example.com")
                .SetProperty(a => a.OrganizationName, "測試團隊"));

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = project,
            ClientType = ClientTypes.Confidential,
            ClientSecret = "placeholder-secret-for-test",
            ConsentType = ConsentTypes.Explicit,
            Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token },
        };
        foreach (var uri in redirectUris.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            descriptor.RedirectUris.Add(new Uri(uri));
        }

        foreach (var uri in postLogoutUris.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            descriptor.PostLogoutRedirectUris.Add(new Uri(uri));
        }

        foreach (var s in scopes.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            descriptor.Permissions.Add(Permissions.Prefixes.Scope + s);
        }

        descriptor.Properties[ClientProperties.PendingApproval] = System.Text.Json.JsonSerializer.SerializeToElement(true);
        await applications.CreateAsync(descriptor);
    }

    [When("開發者修改專案 \"([^\"]*)\" 的欄位 \"([^\"]*)\" 為 \"([^\"]*)\"")]
    public async Task When開發者修改欄位(string project, string field, string value)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var appId = testBase.Applications[project].Id;
        var clientId = testBase.Applications[project].ClientId;

        switch (field)
        {
            case "name":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Name, value));
                break;
            case "description":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Description, value));
                break;
            case "contactEmail":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ContactEmail, value));
                break;
            case "logoUrl":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LogoUrl, value));
                break;
            case "homepageUrl":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.HomepageUrl, value));
                break;
            case "purpose":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Purpose, value));
                break;
            case "organizationName":
                await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.OrganizationName, value));
                break;
            case "pendingFieldRequired":
                await dbContext.ApplicationFieldConsents
                    .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StagePending)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Required, bool.Parse(value)));
                break;
            case "pendingFieldPurpose":
                await dbContext.ApplicationFieldConsents
                    .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StagePending)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Purpose, value));
                break;
            default:
            {
                var client = (await clients.FindByClientIdAsync(clientId))!;
                var descriptor = new OpenIddictApplicationDescriptor();
                await clients.PopulateAsync(descriptor, client);
                if (field == "clientType")
                {
                    descriptor.ClientType = value == "Public" ? ClientTypes.Public : ClientTypes.Confidential;
                    if (descriptor.ClientType == ClientTypes.Public)
                    {
                        descriptor.ClientSecret = null;
                    }
                }
                else if (field == "redirectUris")
                {
                    descriptor.RedirectUris.Clear();
                    foreach (var u in value.Split('、', StringSplitOptions.RemoveEmptyEntries))
                    {
                        descriptor.RedirectUris.Add(new Uri(u));
                    }
                }
                else if (field == "postLogoutRedirectUris")
                {
                    descriptor.PostLogoutRedirectUris.Clear();
                    foreach (var u in value.Split('、', StringSplitOptions.RemoveEmptyEntries))
                    {
                        descriptor.PostLogoutRedirectUris.Add(new Uri(u));
                    }
                }
                else if (field == "scopes")
                {
                    foreach (var p in descriptor.Permissions.Where(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal)).ToList())
                    {
                        descriptor.Permissions.Remove(p);
                    }

                    foreach (var s in value.Split('、', StringSplitOptions.RemoveEmptyEntries))
                    {
                        descriptor.Permissions.Add(Permissions.Prefixes.Scope + s);
                    }
                }

                await clients.UpdateAsync(client, descriptor);
                break;
            }
        }
    }

    [When("開發者將專案 \"([^\"]*)\" 的名稱改為 \"([^\"]*)\" 且簡介改為 \"([^\"]*)\"")]
    public async Task When修改名稱與簡介(string project, string name, string description)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var appId = testBase.Applications[project].Id;
        await dbContext.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Name, name).SetProperty(a => a.Description, description));
    }

    [When("開發者以相反順序重寫專案 \"([^\"]*)\" 的 Redirect URI、Scope 與待審欄位")]
    public async Task When相反順序重寫(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var appId = testBase.Applications[project].Id;
        var client = (await clients.FindByClientIdAsync(testBase.Applications[project].ClientId))!;
        var descriptor = new OpenIddictApplicationDescriptor();
        await clients.PopulateAsync(descriptor, client);

        var uris = descriptor.RedirectUris.Reverse().ToList();
        descriptor.RedirectUris.Clear();
        foreach (var u in uris)
        {
            descriptor.RedirectUris.Add(u);
        }

        var scopePerms = descriptor.Permissions
            .Where(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
            .Reverse()
            .ToList();
        foreach (var p in scopePerms)
        {
            descriptor.Permissions.Remove(p);
        }

        foreach (var p in scopePerms)
        {
            descriptor.Permissions.Add(p);
        }

        await clients.UpdateAsync(client, descriptor);

        var pending = await dbContext.ApplicationFieldConsents
            .AsNoTracking()
            .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StagePending)
            .OrderByDescending(c => c.Field)
            .ToListAsync();
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == appId && c.Stage == MemberConsentFields.StagePending)
            .ExecuteDeleteAsync();
        foreach (var item in pending)
        {
            dbContext.ApplicationFieldConsents.Add(new ManagedApplicationFieldConsent
            {
                Id = Guid.NewGuid(),
                ApplicationId = appId,
                Stage = MemberConsentFields.StagePending,
                Field = item.Field,
                Required = item.Required,
                Purpose = item.Purpose,
            });
        }

        await dbContext.SaveChangesAsync();
    }

    [When("專案 \"([^\"]*)\" 經其他途徑變為 \"([^\"]*)\"（含 Client 停用標記）")]
    public async Task When專案經其他途徑變為停用(string project, string status)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var appId = testBase.Applications[project].Id;
        var parsed = Enum.Parse<ApplicationStatus>(status);
        await dbContext.Applications.Where(a => a.Id == appId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, parsed));

        var client = (await clients.FindByClientIdAsync(testBase.Applications[project].ClientId))!;
        var descriptor = new OpenIddictApplicationDescriptor();
        await clients.PopulateAsync(descriptor, client);
        descriptor.Properties[ClientProperties.PendingApproval] = System.Text.Json.JsonSerializer.SerializeToElement(false);
        descriptor.Properties[ClientProperties.Suspended] = System.Text.Json.JsonSerializer.SerializeToElement(parsed == ApplicationStatus.Suspended);
        await clients.UpdateAsync(client, descriptor);
    }

    [Then("回應的應用程式版本識別應等於再次查詢詳情的版本識別")]
    public async Task Then回應應用程式版本等於詳情()
    {
        var returned = testBase.LastBody.GetProperty("application").GetProperty("reviewVersion").GetString();
        Assert.False(string.IsNullOrWhiteSpace(returned));
        var fetched = await testBase.TryGetReviewVersionAsync("Root", testBase.Applications.Single(kv => kv.Value.Id == testBase.LastBody.GetProperty("application").GetProperty("id").GetGuid()).Key);
        Assert.Equal(fetched, returned);
    }

    [Then("清單中所有專案的版本識別應為空字串")]
    public void Then清單版本應為空字串()
    {
        foreach (var item in testBase.LastBody.GetProperty("items").EnumerateArray())
        {
            Assert.True(item.TryGetProperty("reviewVersion", out var prop));
            Assert.Equal(string.Empty, prop.GetString());
        }
    }

    private async Task<List<ManagedApiKey>> LoadApiKeysAsync(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var id = testBase.Applications[project].Id;
        return await dbContext.ApiKeys.AsNoTracking().Where(key => key.ApplicationId == id).ToListAsync();
    }

    private async Task<(List<string?> Authorizations, List<string?> Tokens)> LoadOAuthStatusesAsync(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        var client = (await clients.FindByClientIdAsync(testBase.Applications[project].ClientId))!;
        var clientId = (await clients.GetIdAsync(client))!;

        var authorizationStatuses = new List<string?>();
        await foreach (var authorization in authorizations.FindByApplicationIdAsync(clientId))
        {
            authorizationStatuses.Add(await authorizations.GetStatusAsync(authorization));
        }

        var tokenStatuses = new List<string?>();
        await foreach (var token in tokens.FindByApplicationIdAsync(clientId))
        {
            tokenStatuses.Add(await tokens.GetStatusAsync(token));
        }

        return (authorizationStatuses, tokenStatuses);
    }

    private async Task<bool> IsClientSuspendedAsync(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var client = (await clients.FindByClientIdAsync(testBase.Applications[project].ClientId))!;
        var properties = await clients.GetPropertiesAsync(client);
        return properties.TryGetValue(ClientProperties.Suspended, out var suspended) && suspended.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    private async Task<bool> IsClientPendingApprovalAsync(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var client = (await clients.FindByClientIdAsync(testBase.Applications[project].ClientId))!;
        var properties = await clients.GetPropertiesAsync(client);
        return properties.TryGetValue(ClientProperties.PendingApproval, out var pending) && pending.ValueKind == System.Text.Json.JsonValueKind.True;
    }
}
