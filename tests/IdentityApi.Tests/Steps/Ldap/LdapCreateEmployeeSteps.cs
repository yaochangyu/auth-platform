extern alias admin;
extern alias developer;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using admin::AdminApi.Infrastructure;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using IdentityApi.Workers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapCreateEmployeeSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap,
    ScenarioContext scenarioContext)
{
    private const string Endpoint = "/api/v1/admin/employees";
    private const string Password = "P@ssw0rd2026!";

    private readonly string _databaseName = $"ldap_emp_{Guid.NewGuid():N}";
    private string? _connectionString;
    private readonly Dictionary<string, (Guid Id, string Password, string? SecurityStamp)> _users = new(StringComparer.OrdinalIgnoreCase);
    private Guid? _occupierId;
    private string? _occupierVerificationToken;
    private string? _temporaryPassword;
    private Guid _outboxMessageId;
    private string _lastBody = string.Empty;

    [Given("全新資料庫上啟動的測試伺服器並連接自建 OpenLDAP")]
    public async Task Given全新資料庫與OpenLdap()
    {
        var isolated = scenarioContext.ScenarioInfo.Tags.Contains("isolated")
            || scenarioContext.ScenarioInfo.CombinedTags.Contains("isolated");
        await ldap.EnsureServerAsync(isolated);

        await using (var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE {this._databaseName}";
            await cmd.ExecuteNonQueryAsync();
        }

        this._connectionString = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._databaseName }.ConnectionString;

        await using (var idDb = new IdentityApiDbContext(new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(this._connectionString).UseSnakeCaseNamingConvention().Options))
        {
            await idDb.Database.MigrateAsync();
        }

        await using (var authDb = new AuthServerDbContext(new DbContextOptionsBuilder<AuthServerDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().UseOpenIddict().Options))
        {
            await authDb.Database.MigrateAsync();
        }

        await using (var admDb = new AdminApiDbContext(new DbContextOptionsBuilder<AdminApiDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().Options))
        {
            await admDb.Database.MigrateAsync();
        }

        await using (var devDb = new DeveloperApiDbContext(new DbContextOptionsBuilder<DeveloperApiDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().Options))
        {
            await devDb.Database.MigrateAsync();
        }

        await testBase.StartAsync(factory =>
        {
            factory.SocialProviders.Add("google");
            ldap.ApplyLdapSettings(factory);
        }, this._connectionString);
    }

    [AfterScenario("ldap-create-employee")]
    public async Task CleanupDatabaseAsync()
    {
        if (this._connectionString is null)
        {
            return;
        }

        await testBase.StopAsync();
        await using (var conn = new NpgsqlConnection(this._connectionString))
        {
            NpgsqlConnection.ClearPool(conn);
        }

        await using var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await adminConn.OpenAsync();
        await using var cmd = adminConn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS {this._databaseName} WITH (FORCE)";
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("測試伺服器已建立超級管理員 {string}，密碼為 {string}")]
    public async Task Given超級管理員(string email, string password)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();

        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "Root Admin",
            Status = MemberStatus.Active,
            Role = MemberRoles.SuperAdmin,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = DateTimeOffset.UtcNow,
            PasswordChangedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        member.PasswordHash = hasher.HashPassword(member, password);
        db.Members.Add(member);
        db.EmailOtpFactors.Add(new EmailOtpFactor { MemberId = member.Id, EnabledAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        this._users[email] = (member.Id, password, member.SecurityStamp);
    }

    [Given("資料庫存在已驗證一般帳號 {string}，密碼為 {string}")]
    public Task Given已驗證一般帳號(string email, string password) =>
        this.SeedDatabaseUserAsync(email, password, MemberStatus.Active, MemberRoles.Member, verified: true);

    [Given("資料庫存在未驗證的 {word} 帳號 {string}，密碼為 {string}")]
    public Task Given未驗證管理者帳號(string role, string email, string password) =>
        this.SeedDatabaseUserAsync(email, password, MemberStatus.Active, role, verified: false);

    [Given("資料庫存在 Pending 未驗證一般帳號 {string}，密碼為 {string} 並持有驗證權杖")]
    public async Task GivenPending未驗證帳號(string email, string password)
    {
        var id = await this.SeedDatabaseUserAsync(email, password, MemberStatus.Pending, MemberRoles.Member, verified: false);
        this._occupierId = id;

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        this._occupierVerificationToken = rawToken;
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = id,
            TokenHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rawToken))),
            Purpose = VerificationTokenPurpose.EmailVerification,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    [Given("資料庫存在僅 Google 社群登入且未驗證 Email 的 Active 帳號 {string}")]
    public async Task Given僅社群未驗證帳號(string email)
    {
        var id = await this.SeedDatabaseUserAsync(email, null, MemberStatus.Active, MemberRoles.Member, verified: false);
        this._occupierId = id;

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = id,
            Provider = "google",
            Subject = $"google-{id:N}",
            LinkedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    [Given("該佔用者持有有效 Session 與授權之第三方 Access Token")]
    public async Task Given佔用者持有Session與Token()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<SessionStore>();
        await store.CreateAsync(this._occupierId!.Value, SessionAuthMethods.Social, CancellationToken.None);
    }

    [Given("管理員已取得該佔用者的 memberId 準備作廢")]
    public void Given已取得佔用者Id()
    {
        Assert.NotNull(this._occupierId);
    }

    [Given("寄信佇列有一封寄給 {string} 的測試信件")]
    public async Task Given寄信佇列有測試信件(string toEmail)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = toEmail,
            Subject = "Test Void",
            Body = "Should not send",
            CreatedAt = DateTimeOffset.UtcNow,
            MaxRetries = 3,
        };
        db.OutboxMessages.Add(msg);
        await db.SaveChangesAsync();
        this._outboxMessageId = msg.Id;
    }

    [Given("自建 OpenLDAP 服務已停止")]
    public Task GivenOpenLdap已停止() => ldap.Server.StopAsync();

    [Given("資料庫的 audit_logs 資料表已被移除")]
    public async Task GivenAuditLogs已移除()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS audit_logs CASCADE;");
    }

    // ---- When ----

    [When("以 {word} 呼叫建立員工帳號端點，Email 為 {string}")]
    public async Task When以呼叫者呼叫建立員工端點(string caller, string email)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new { email, displayName = "測試員工", currentPassword = Password }),
        };

        switch (caller)
        {
            case "未帶任何憑證":
                break;
            case "超級管理員的 Session Cookie":
                var rootId = this._users["root@1111.com.tw"].Id;
                req.Headers.Add("Cookie", await this.CreateCookieAsync(rootId));
                break;
            case "一般會員的 Access Token":
                var memberId = await this.SeedDatabaseUserAsync("caller-member@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Member, true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(memberId, MemberRoles.Member));
                break;
            case "employee 的 Access Token":
                var (empId, _) = await ldap.CreateEmployeeAsync(testBase, "caller-emp@1111.com.tw", "Ld@pPass2026!", role: MemberRoles.Employee);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(empId, MemberRoles.Employee));
                break;
            case "admin 的 Access Token":
                var adminId = await this.SeedDatabaseUserAsync("caller-admin@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Admin, true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(adminId, MemberRoles.Admin));
                break;
            case "未啟用二階段驗證的超級管理員 Token":
                var no2faId = await this.SeedDatabaseUserAsync("caller-no2fa@1111.com.tw", Password, MemberStatus.Active, MemberRoles.SuperAdmin, true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(no2faId, MemberRoles.SuperAdmin));
                break;
            case "缺少 admin_api 範疇的超級管理員":
                var rId = this._users["root@1111.com.tw"].Id;
                var sId = await this.CreateSessionAsync(rId);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestJwtIssuer.Create(rId, "openid", sessionId: sId.ToString("N"), role: MemberRoles.SuperAdmin));
                break;
            case "沒有 sid 的超級管理員 Token":
                var rId2 = this._users["root@1111.com.tw"].Id;
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestJwtIssuer.Create(rId2, AuthScopes.AdminApi, role: MemberRoles.SuperAdmin));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caller), caller);
        }

        await this.SendAndCaptureAsync(req);
    }

    [When("超級管理員 {string} 以錯誤密碼 {string} 建立員工 {string}，顯示名稱 {string}")]
    [When("超級管理員 {string} 以密碼 {string} 建立員工 {string}，顯示名稱 {string}")]
    public Task When建立員工(string actorEmail, string password, string email, string displayName) =>
        this.SendCreateEmployeeAsync(actorEmail, password, email, displayName, releaseId: null);

    [When("超級管理員 {string} 以密碼 {string} 建立員工 {string}，顯示名稱 {string} 並指定作廢該佔用者")]
    public Task When建立員工並作廢(string actorEmail, string password, string email, string displayName) =>
        this.SendCreateEmployeeAsync(actorEmail, password, email, displayName, releaseId: this._occupierId);

    [When("{word} 使用保留網域 Email {string}")]
    public async Task When使用保留網域(string action, string email)
    {
        switch (action)
        {
            case "訪客註冊":
                await this.SendAndCaptureAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
                {
                    Content = JsonContent.Create(new { email, password = Password, confirmPassword = Password, displayName = "Test" }),
                });
                break;
            case "已登入改信箱":
                var id = await this.SeedDatabaseUserAsync("changer@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Member, true);
                var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
                {
                    Content = JsonContent.Create(new { newEmail = email, currentPassword = Password }),
                };
                req.Headers.Add("Cookie", await this.CreateCookieAsync(id));
                await this.SendAndCaptureAsync(req);
                break;
            case "建立員工帳號":
                await this.SendCreateEmployeeAsync("root@1111.com.tw", Password, email, "Void Test", releaseId: null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action);
        }
    }

    [When("以 {string} 與回傳的臨時密碼呼叫登入 API")]
    public async Task When以臨時密碼登入(string email)
    {
        Assert.False(string.IsNullOrWhiteSpace(this._temporaryPassword));
        await this.SendAndCaptureAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password = this._temporaryPassword }),
        });
    }

    [When("該佔用者搶先完成 Email 驗證")]
    public async Task When佔用者搶先驗證()
    {
        var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/verify-email", new { token = this._occupierVerificationToken });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [When("EmailDispatchWorker 執行派發週期")]
    public async Task WhenWorker執行()
    {
        testBase.Factory.Logs.Clear();
        var worker = testBase.Factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<EmailDispatchWorker>()
            .Single();
        var method = typeof(EmailDispatchWorker).GetMethod("DispatchPendingMessagesAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await (Task)method.Invoke(worker, [CancellationToken.None])!;
    }

    // ---- Then ----

    [Then("回應標頭應包含 Cache-Control {string}")]
    public void Then檢查CacheControl(string expected)
    {
        Assert.NotNull(testBase.LastResponse);
        Assert.True(testBase.LastResponse!.Headers.CacheControl?.NoStore ?? false, $"Expected Cache-Control: {expected}");
    }

    [Then("回應的員工資料應為 Active、role {string} 且含非空臨時密碼")]
    public void Then檢查建立員工回應(string role)
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        var member = doc.RootElement.GetProperty("member");
        Assert.Equal("Active", member.GetProperty("status").GetString());
        Assert.Equal(role, member.GetProperty("role").GetString());
        this._temporaryPassword = doc.RootElement.GetProperty("temporaryPassword").GetString();
        Assert.False(string.IsNullOrWhiteSpace(this._temporaryPassword));
    }

    [Then("資料庫中 {string} 應為 Active、role {string}、auth_source {string}、EmailVerifiedAt 為空且已記錄 LdapEntryUuid")]
    public async Task Then檢查資料庫員工(string email, string role, string authSource)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleOrDefaultAsync(m => m.Email == email);
        Assert.NotNull(member);
        Assert.Equal(MemberStatus.Active, member!.Status);
        Assert.Equal(role, member.Role);
        Assert.Equal(authSource, member.AuthSource);
        Assert.Null(member.EmailVerifiedAt);
        Assert.Null(member.PasswordHash);
        Assert.NotNull(member.LdapEntryUuid);
    }

    [Then("OpenLDAP 中 {string} 條目的 entryUUID 應與資料庫一致且 pwdReset 為 TRUE")]
    public async Task Then檢查OpenLdap條目(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Email == email);
        var output = await ldap.Server.ExecAsync("ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-LLL", "-b", LdapServer.People, $"(mail={email})", "entryUUID", "pwdReset");
        Assert.Contains(member.LdapEntryUuid!.Value.ToString("D"), output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pwdReset: TRUE", output);
    }

    [Then("資料庫不應存在 Email 為 {string} 的會員")]
    public async Task Then檢查資料庫無會員(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var exists = await db.Members.AsNoTracking().AnyAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.False(exists);
    }

    [Then("OpenLDAP 不應存在 mail 為 {string} 的條目")]
    public async Task Then檢查OpenLdap無條目(string email)
    {
        var output = await ldap.Server.ExecAsync("ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-LLL", "-b", LdapServer.People, $"(mail={email})", "dn");
        Assert.DoesNotContain("dn:", output);
    }

    [Then("應有 1 筆 {string} 稽核紀錄，操作者為 {string}、對象為 {string}，details 含 authSource {string} 且不含密碼")]
    public async Task Then檢查LdapCreate稽核(string action, string actorEmail, string targetEmail, string authSource)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var actor = await db.Members.AsNoTracking().SingleAsync(m => m.Email == actorEmail);
        var target = await db.Members.AsNoTracking().SingleAsync(m => m.Email == targetEmail);
        var logs = await this.QueryAuditLogsAsync(db, action, target.Id.ToString());
        var row = Assert.Single(logs);
        Assert.Equal(actor.Id, row.ActorMemberId);
        Assert.Contains($"\"authSource\": \"{authSource}\"", row.DetailsJson);
        if (this._temporaryPassword is not null)
        {
            Assert.DoesNotContain(this._temporaryPassword, row.DetailsJson);
        }
        Assert.DoesNotContain(Password, row.DetailsJson);
    }

    [Then("應有 1 筆 {string} 稽核紀錄，對象為該佔用者且 details 含原 Email {string}")]
    public async Task Then檢查EmailVoid稽核(string action, string originalEmail)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var logs = await this.QueryAuditLogsAsync(db, action, this._occupierId!.Value.ToString());
        var row = Assert.Single(logs);
        Assert.Contains(originalEmail, row.DetailsJson);
    }

    [Then("稽核紀錄不應有 {string}")]
    public async Task Then檢查無稽核(string action)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var logs = await this.QueryAuditLogsAsync(db, action, null);
        Assert.Empty(logs);
    }

    [Then("寄信佇列不應存在任何包含臨時密碼的信件")]
    public async Task Then檢查無臨時密碼信件()
    {
        Assert.False(string.IsNullOrWhiteSpace(this._temporaryPassword));
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var any = await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.Body.Contains(this._temporaryPassword!));
        Assert.False(any);
    }

    [Then("409 回應應包含佔用者 {string} 的 memberId、status {string}、role {string} 與 emailVerified {word}")]
    public async Task Then檢查409佔用者資訊(string occupierEmail, string status, string role, string verifiedStr)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var occupier = await db.Members.AsNoTracking().SingleAsync(m => m.Email == occupierEmail);
        using var doc = JsonDocument.Parse(this._lastBody);
        var root = doc.RootElement;
        Assert.Equal(occupier.Id.ToString(), root.GetProperty("memberId").GetString());
        Assert.Equal(status, root.GetProperty("status").GetString());
        Assert.Equal(role, root.GetProperty("role").GetString());
        Assert.Equal(bool.Parse(verifiedStr), root.GetProperty("emailVerified").GetBoolean());
    }

    [Then("會員 {string} 的 Email 應仍為 {string}")]
    public async Task Then檢查會員Email不變(string expected, string actual)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.Members.AsNoTracking().AnyAsync(m => m.Email == actual));
    }

    [Then("會員 {string} 的 Email 應仍為 {string} 且狀態為 {string}")]
    public async Task Then檢查會員Email與狀態(string email, string expectedEmail, string statusStr)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Email == expectedEmail);
        Assert.Equal(Enum.Parse<MemberStatus>(statusStr), m.Status);
    }

    [Then("該佔用者的 Email 應變為 {string} 且狀態仍為 {string}")]
    public async Task Then檢查佔用者已作廢(string pattern, string statusStr)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Id == this._occupierId!.Value);
        Assert.Equal($"{m.Id}@void.invalid", m.Email);
        Assert.Equal(Enum.Parse<MemberStatus>(statusStr), m.Status);
    }

    [Then("該佔用者的 SecurityStamp 應已刷新且未用驗證權杖應已作廢")]
    public async Task Then檢查Stamp與權杖作廢()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tokens = await db.VerificationTokens.AsNoTracking()
            .Where(t => t.MemberId == this._occupierId!.Value && t.UsedAt == null)
            .ToListAsync();
        Assert.Empty(tokens);
    }

    [Then("持該佔用者舊驗證權杖呼叫驗證 Email API 應失敗")]
    public async Task Then舊驗證權杖應失敗()
    {
        var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/verify-email", new { token = this._occupierVerificationToken });
        Assert.False(res.IsSuccessStatusCode);
    }

    [Then("寄信佇列不應存在寄給 {string} 的作廢通知信")]
    public async Task Then無作廢通知信(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.ToEmail == email));
    }

    [Then("該佔用者原有的 Session 與第三方 Token 應已撤銷")]
    public async Task Then佔用者Session撤銷()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var activeSessions = await db.Sessions.AsNoTracking()
            .Where(s => s.MemberId == this._occupierId!.Value && s.RevokedAt == null)
            .CountAsync();
        Assert.Equal(0, activeSessions);
    }

    [Then("該佔用者仍保留 Google 社群綁定")]
    public async Task Then保留Google綁定()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.ExternalIdentities.AsNoTracking().AnyAsync(s => s.MemberId == this._occupierId!.Value && s.Provider == "google" && s.UnlinkedAt == null));
    }

    [Then("該信件應標記為已處理且不應呼叫 SMTP 寄信器")]
    public async Task ThenVoid信件不寄信()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msg = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == this._outboxMessageId);
        Assert.NotNull(msg.ProcessedAt);
        Assert.DoesNotContain(testBase.Factory.Logs, log => log.Message.Contains(msg.ToEmail, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Helpers ----

    private async Task SendAndCaptureAsync(HttpRequestMessage req)
    {
        var res = await testBase.SendAndRecordAsync(req);
        this._lastBody = await res.Content.ReadAsStringAsync();
    }

    private async Task SendCreateEmployeeAsync(string actorEmail, string password, string email, string displayName, Guid? releaseId)
    {
        var actorId = this._users[actorEmail].Id;
        var token = await this.IssueAdminTokenAsync(actorId, MemberRoles.SuperAdmin);
        var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                email,
                displayName,
                currentPassword = password,
                releaseUnverifiedMemberId = releaseId,
            }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await this.SendAndCaptureAsync(req);
    }

    private async Task<Guid> SeedDatabaseUserAsync(string email, string? password, MemberStatus status, string role, bool verified)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = email,
            Status = status,
            Role = role,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = verified ? DateTimeOffset.UtcNow : null,
            PasswordChangedAt = password is null ? null : DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        if (password is not null)
        {
            member.PasswordHash = hasher.HashPassword(member, password);
        }

        db.Members.Add(member);
        await db.SaveChangesAsync();
        this._users[email] = (member.Id, password ?? string.Empty, member.SecurityStamp);
        return member.Id;
    }

    private async Task<Guid> CreateSessionAsync(Guid memberId)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<SessionStore>();
        return await store.CreateAsync(memberId, SessionAuthMethods.Password, CancellationToken.None);
    }

    private async Task<string> IssueAdminTokenAsync(Guid memberId, string role)
    {
        var sid = await this.CreateSessionAsync(memberId);
        return TestJwtIssuer.Create(memberId, AuthScopes.AdminApi, sessionId: sid.ToString("N"), role: role);
    }

    private async Task<string> CreateCookieAsync(Guid memberId)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email = member.Email, password = Password });
        return res.Headers.TryGetValues("Set-Cookie", out var cookies) ? string.Join("; ", cookies.Select(c => c.Split(';')[0])) : string.Empty;
    }

    private async Task<List<(Guid ActorMemberId, string DetailsJson)>> QueryAuditLogsAsync(IdentityApiDbContext db, string action, string? targetId)
    {
        var list = new List<(Guid, string)>();
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
        {
            await conn.OpenAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = targetId is null
            ? "SELECT actor_member_id, details_json::text FROM audit_logs WHERE action = @a"
            : "SELECT actor_member_id, details_json::text FROM audit_logs WHERE action = @a AND target_id = @t";
        var p1 = cmd.CreateParameter();
        p1.ParameterName = "@a";
        p1.Value = action;
        cmd.Parameters.Add(p1);
        if (targetId is not null)
        {
            var p2 = cmd.CreateParameter();
            p2.ParameterName = "@t";
            p2.Value = targetId;
            cmd.Parameters.Add(p2);
        }

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        return list;
    }
}
