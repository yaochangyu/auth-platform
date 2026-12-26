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
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using IdentityApi.Workers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapCreateEmployeeSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap,
    ScenarioContext scenarioContext)
{
    private const string Endpoint = "/api/v1/admin/employees";
    private const string Password = "P@ssw0rd2026!";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    private readonly string _databaseName = $"ldap_emp_{Guid.NewGuid():N}";
    private string? _connectionString;
    private readonly Dictionary<string, (Guid Id, string Password, string? SecurityStamp)> _users = new(StringComparer.OrdinalIgnoreCase);
    private Guid? _occupierId;
    private string? _occupierSecurityStampBefore;
    private string? _occupierVerificationToken;
    private string? _occupierSubject;
    private string? _temporaryPassword;
    private Guid _outboxMessageId;
    private string _lastBody = string.Empty;
    private string? _socialRedirectLocation;
    private string? _socialCookies;
    private NpgsqlConnection? _lockConn;
    private NpgsqlTransaction? _lockTx;
    private Task<HttpResponseMessage>? _pendingVerifyTask;
    private HttpClient? _overrideClient;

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
        if (this._lockTx is not null)
        {
            await this._lockTx.DisposeAsync();
            this._lockTx = null;
        }

        if (this._lockConn is not null)
        {
            await this._lockConn.DisposeAsync();
            this._lockConn = null;
        }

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
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var now = testBase.TimeProvider.GetUtcNow();

        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "Root Admin",
            Status = MemberStatus.Active,
            Role = MemberRoles.SuperAdmin,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = now,
            PasswordChangedAt = now,
            CreatedAt = now,
        };
        member.PasswordHash = hasher.HashPassword(member, password);
        db.Members.Add(member);
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = member.Id,
            ProtectedSecret = protector.Protect(TotpSecret),
            CreatedAt = now,
            EnabledAt = now,
        });
        await db.SaveChangesAsync();
        this._users[email] = (member.Id, password, member.SecurityStamp);
    }

    [Given("資料庫存在已驗證一般帳號 {string}，密碼為 {string}")]
    public async Task Given已驗證一般帳號(string email, string password) =>
        this._occupierId = await this.SeedDatabaseUserAsync(email, password, MemberStatus.Active, MemberRoles.Member, verified: true);

    [Given("資料庫存在未驗證的 {word} 帳號 {string}，密碼為 {string}")]
    public async Task Given未驗證管理者帳號(string role, string email, string password) =>
        this._occupierId = await this.SeedDatabaseUserAsync(email, password, MemberStatus.Active, role, verified: false);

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

    [Given("該佔用者另有未用的 Email 驗證碼與信任裝置")]
    public async Task Given佔用者有EmailOtp與信任裝置()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.EmailOtps.Add(new EmailOtp
        {
            MemberId = this._occupierId!.Value,
            CodeHash = Convert.ToHexString(SHA256.HashData("123456"u8)),
            SentAt = now,
            ExpiresAt = now.AddMinutes(10),
        });
        db.TrustedDevices.Add(new TrustedDevice
        {
            Id = Guid.NewGuid(),
            MemberId = this._occupierId!.Value,
            TokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))),
            CreatedAt = now,
            ExpiresAt = now.AddDays(30),
        });
        await db.SaveChangesAsync();
    }

    [Given("資料庫存在僅 Google 社群登入且未驗證 Email 的 Active 帳號 {string}")]
    public async Task Given僅社群未驗證帳號(string email)
    {
        var id = await this.SeedDatabaseUserAsync(email, null, MemberStatus.Active, MemberRoles.Member, verified: false);
        this._occupierId = id;
        this._occupierSubject = $"google-{id:N}";

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = id,
            Provider = "google",
            Subject = this._occupierSubject,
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

        var apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var app = await apps.FindByClientIdAsync("e2e-third-party") ?? await apps.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = "e2e-third-party",
            DisplayName = "Third Party",
            RedirectUris = { new Uri("https://rp.example.com/cb") },
            Permissions = { Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.GrantTypes.AuthorizationCode },
        });
        var appId = (await apps.GetIdAsync(app))!;

        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var auth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = appId,
            Subject = this._occupierId!.Value.ToString(),
            Status = Statuses.Valid,
            Type = AuthorizationTypes.Permanent,
            Scopes = { "openid", "offline_access" },
        });
        var authId = (await authorizations.GetIdAsync(auth))!;

        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        await tokens.CreateAsync(new OpenIddictTokenDescriptor
        {
            ApplicationId = appId,
            AuthorizationId = authId,
            Subject = this._occupierId!.Value.ToString(),
            Status = Statuses.Valid,
            Type = TokenTypeHints.AccessToken,
            Payload = $"at-{Guid.NewGuid():N}",
            CreationDate = DateTimeOffset.UtcNow,
            ExpirationDate = DateTimeOffset.UtcNow.AddHours(1),
        });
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

    [Given("資料庫設定在寫入 {string} 稽核時失敗")]
    public async Task GivenAuditInsert失敗(string action)
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE OR REPLACE FUNCTION fail_ldap_create_audit() RETURNS trigger AS $$
            BEGIN
                IF NEW.action = '{action}' THEN
                    RAISE EXCEPTION 'simulated audit failure';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_fail_ldap_create_audit
            BEFORE INSERT ON audit_logs
            FOR EACH ROW EXECUTE FUNCTION fail_ldap_create_audit();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("資料庫設定在刪除信任裝置時失敗")]
    public async Task Given刪除信任裝置失敗()
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE FUNCTION fail_trusted_device_delete() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'simulated database error' USING ERRCODE = '42501';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_fail_trusted_device_delete
            BEFORE DELETE ON trusted_devices
            FOR EACH STATEMENT EXECUTE FUNCTION fail_trusted_device_delete();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("資料庫存在未驗證的 LDAP 員工 {string} 並持有員工驗證權杖")]
    public async Task Given未驗證Ldap員工與權杖(string email)
    {
        var (id, _) = await ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: false);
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
            Purpose = VerificationTokenPurpose.EmployeeEmailVerification,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private sealed class ReadbackFailingDirectoryAccounts(IdentityApi.Directories.IDirectoryAccounts inner)
        : IdentityApi.Directories.IDirectoryAccounts
    {
        public Task<DateTimeOffset?> ChangeOwnPasswordAsync(Member member, string currentPassword, string newPassword, CancellationToken cancellationToken) =>
            inner.ChangeOwnPasswordAsync(member, currentPassword, newPassword, cancellationToken);

        public Task<DateTimeOffset?> SetPasswordAsync(Member member, string newPassword, bool mustChange, CancellationToken cancellationToken) =>
            inner.SetPasswordAsync(member, newPassword, mustChange, cancellationToken);

        public Task<IdentityApi.Directories.DirectoryPasswordState> ReadStateAsync(Member member, CancellationToken cancellationToken) =>
            inner.ReadStateAsync(member, cancellationToken);

        public async Task<(Guid EntryUuid, DateTimeOffset? PasswordChangedAt)> CreateEmployeeAsync(
            Guid memberId, string email, string temporaryPassword, CancellationToken cancellationToken)
        {
            await inner.CreateEmployeeAsync(memberId, email, temporaryPassword, cancellationToken);
            throw new IdentityApi.Directories.DirectoryUnavailableException("simulated readback/timeout failure after LDAP add");
        }

        public Task DeleteEntryAsync(Guid memberId, CancellationToken cancellationToken) =>
            inner.DeleteEntryAsync(memberId, cancellationToken);

        public Task SetEndTimeAsync(Guid memberId, bool suspended, CancellationToken cancellationToken) =>
            inner.SetEndTimeAsync(memberId, suspended, cancellationToken);

        public Task UpdateMailAsync(Guid memberId, string email, CancellationToken cancellationToken) =>
            inner.UpdateMailAsync(memberId, email, cancellationToken);

        public Task<IReadOnlyList<IdentityApi.Directories.DirectoryEntrySnapshot>> ListAllEntriesAsync(CancellationToken cancellationToken) =>
            inner.ListAllEntriesAsync(cancellationToken);

        public Task<IdentityApi.Directories.DirectoryEntrySnapshot?> TryReadEntryAsync(Guid memberId, CancellationToken cancellationToken) =>
            inner.TryReadEntryAsync(memberId, cancellationToken);

        public Task CheckHealthAsync(CancellationToken cancellationToken) =>
            inner.CheckHealthAsync(cancellationToken);
    }

    [Given("目錄服務設定在新增條目後讀回失敗")]
    public void Given目錄新增後讀回失敗()
    {
        this._overrideClient = testBase.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.AddSingleton<IdentityApi.Directories.IDirectoryAccounts>(sp =>
                    new ReadbackFailingDirectoryAccounts(sp.GetRequiredService<IdentityApi.Directories.OpenLdapDirectoryService>()))))
            .CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    [Given("資料庫設定在寫入 LDAP 會員時觸發唯一索引衝突")]
    public async Task Given寫入Ldap會員觸發唯一索引衝突()
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE OR REPLACE FUNCTION trigger_unique_violation_for_ldap() RETURNS trigger AS $$
            BEGIN
                IF NEW.auth_source = 'ldap' THEN
                    RAISE EXCEPTION 'duplicate key value violates unique constraint "ix_members_email_lower"' USING ERRCODE = '23505';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_unique_violation_for_ldap
            BEFORE INSERT ON members
            FOR EACH ROW EXECUTE FUNCTION trigger_unique_violation_for_ldap();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("資料庫設定在提交新增 LDAP 員工時失敗")]
    public async Task GivenCommit新增Ldap員工失敗()
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE OR REPLACE FUNCTION fail_ldap_member_commit() RETURNS trigger AS $$
            BEGIN
                IF NEW.auth_source = 'ldap' THEN
                    RAISE EXCEPTION 'simulated commit failure';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE CONSTRAINT TRIGGER trg_fail_ldap_member_commit
            AFTER INSERT ON members
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION fail_ldap_member_commit();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    // ---- When ----

    [When(@"^以 (.+) 呼叫建立員工帳號端點，Email 為 ""([^""]*)""$")]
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
                var rootCookie = await this.LoginWithSecondFactorAsync("root@1111.com.tw", Password);
                Assert.False(string.IsNullOrWhiteSpace(rootCookie));
                req.Headers.Add("Cookie", rootCookie);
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
    public Task When建立員工並作廢(string actorEmail, string password, string email, string displayName)
    {
        Assert.NotNull(this._occupierId);
        return this.SendCreateEmployeeAsync(actorEmail, password, email, displayName, releaseId: this._occupierId);
    }

    [When("超級管理員 {string} 以密碼 {string} 建立員工 {string}，顯示名稱 {string} 並指定作廢該員工")]
    public async Task When建立員工並作廢員工(string actorEmail, string password, string email, string displayName)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var emp = await db.Members.AsNoTracking().SingleAsync(m => m.Email.ToLower() == email.ToLower());
        await this.SendCreateEmployeeAsync(actorEmail, password, email, displayName, releaseId: emp.Id);
    }

    [When("超級管理員 {string} 以密碼 {string} 建立員工 {string}，顯示名稱 {string} 並指定作廢 {string}")]
    public async Task When建立員工並作廢指定Email(string actorEmail, string password, string email, string displayName, string targetEmail)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var target = await db.Members.AsNoTracking().SingleAsync(m => m.Email == targetEmail);
        await this.SendCreateEmployeeAsync(actorEmail, password, email, displayName, releaseId: target.Id);
    }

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
                req.Headers.Add("Cookie", await this.CreateSimpleCookieAsync("changer@1111.com.tw", Password));
                await this.SendAndCaptureAsync(req);
                break;
            case "社群補填":
                var signupCookie = await this.StartSocialSignupFlowAsync("g-void-fill", null, false);
                var ticket = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(this._socialRedirectLocation!).Query)["ticket"].ToString();
                var compReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/complete")
                {
                    Content = JsonContent.Create(new { ticket, email }),
                };
                compReq.Headers.Add("Cookie", signupCookie);
                await this.SendAndCaptureAsync(compReq);
                break;
            case "建立員工帳號":
                await this.SendCreateEmployeeAsync("root@1111.com.tw", Password, email, "Void Test", releaseId: null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action);
        }
    }

    [When("假 Google 提供者回傳保留網域 Email {string} 進行登入")]
    public async Task When假Google回傳保留網域(string email)
    {
        await this.StartSocialSignupFlowAsync("g-idp-void", email, true);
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
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var occupier = await db.Members.AsNoTracking().SingleAsync(m => m.Id == this._occupierId!.Value);
        var regRes = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register", new { email = occupier.Email });
        Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);

        var outbox = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.ToEmail == occupier.Email && m.Subject == "請驗證您的會員信箱")
            .OrderByDescending(m => m.CreatedAt)
            .FirstAsync();
        var marker = "?token=";
        var token = outbox.Body[(outbox.Body.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].Trim();

        var compRes = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", new
        {
            verificationToken = token,
            displayName = "Race Verified",
            password = Password,
            confirmPassword = Password,
        });
        Assert.Equal(HttpStatusCode.Created, compRes.StatusCode);
    }

    [When("測試交易鎖定該佔用者資料列並送出 Email 驗證請求等待鎖釋放")]
    public Task When鎖定佔用者並送出驗證() =>
        this.LockAndSendWaitingRequestAsync(() => testBase.Client.PostAsJsonAsync("/api/v1/auth/verify-email", new { verificationToken = this._occupierVerificationToken }));

    [When("測試交易鎖定該佔用者資料列並送出重新註冊 {string} 請求等待鎖釋放")]
    public Task When鎖定佔用者並送出重新註冊(string email) =>
        this.LockAndSendWaitingRequestAsync(() => testBase.Client.PostAsJsonAsync("/api/v1/auth/register", new { email }));

    [When("測試交易鎖定該佔用者資料列並送出忘記密碼 {string} 請求等待鎖釋放")]
    public Task When鎖定佔用者並送出忘記密碼(string email) =>
        this.LockAndSendWaitingRequestAsync(() => testBase.Client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email }));

    private async Task LockAndSendWaitingRequestAsync(Func<Task<HttpResponseMessage>> sendRequest)
    {
        this._lockConn = new NpgsqlConnection(this._connectionString);
        await this._lockConn.OpenAsync();
        this._lockTx = await this._lockConn.BeginTransactionAsync();
        await using (var lockCmd = this._lockConn.CreateCommand())
        {
            lockCmd.Transaction = this._lockTx;
            lockCmd.CommandText = "SELECT id FROM members WHERE id = @id FOR UPDATE";
            lockCmd.Parameters.AddWithValue("@id", this._occupierId!.Value);
            await lockCmd.ExecuteScalarAsync();
        }

        this._pendingVerifyTask = sendRequest();

        // 等待目標 Handler 進入等鎖狀態，確保測試的是真正的併發鎖競爭
        await using var pollConn = new NpgsqlConnection(this._connectionString);
        await pollConn.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await using var checkCmd = pollConn.CreateCommand();
            checkCmd.CommandText = "SELECT count(*) FROM pg_stat_activity WHERE datname = @db AND wait_event_type = 'Lock' AND state = 'active'";
            checkCmd.Parameters.AddWithValue("@db", this._databaseName);
            var waiting = (long)(await checkCmd.ExecuteScalarAsync())!;
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("目標請求未進入資料庫列鎖等待（尚未在鎖定範圍內讀取或更新會員列）");
    }

    [When("測試交易將該佔用者作廢為 {string} 並標記權杖已使用後提交")]
    public async Task When交易內作廢並提交(string _)
    {
        await using (var cmd = this._lockConn!.CreateCommand())
        {
            cmd.Transaction = this._lockTx;
            cmd.CommandText = """
                INSERT INTO members (id, email, display_name, status, role, auth_source, ldap_entry_uuid, security_stamp, created_at)
                SELECT gen_random_uuid(), email || '.tmp-new', 'New Staff', 1, 'employee', 'ldap', gen_random_uuid(), @stamp, now()
                FROM members WHERE id = @id AND email LIKE 'rereg.race%';
                UPDATE members SET email = @voidEmail, security_stamp = @stamp WHERE id = @id;
                UPDATE members SET email = replace(email, '.tmp-new', '') WHERE email LIKE 'rereg.race%.tmp-new';
                UPDATE verification_tokens SET used_at = now() WHERE member_id = @id AND used_at IS NULL;
                """;
            cmd.Parameters.AddWithValue("@voidEmail", $"{this._occupierId!.Value}@void.invalid");
            cmd.Parameters.AddWithValue("@stamp", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("@id", this._occupierId!.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        await this._lockTx!.CommitAsync();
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

    [Then("驗證錯誤應包含欄位 {string}")]
    public void Then檢查驗證錯誤欄位(string field)
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors), $"預期 ValidationProblemDetails 含 errors：{this._lastBody}");
        Assert.True(errors.EnumerateObject().Any(p => string.Equals(p.Name, field, StringComparison.OrdinalIgnoreCase)),
            $"預期 errors 含欄位 {field}，實際：{errors}");
    }

    [Then("應導向社群補填 Email 流程")]
    public void Then導向社群補填()
    {
        Assert.NotNull(this._socialRedirectLocation);
        Assert.Contains("ticket=", this._socialRedirectLocation, StringComparison.OrdinalIgnoreCase);
    }

    [Then("資料庫中 {string} 應為 Active、role {string}、auth_source {string}、EmailVerifiedAt 為空、已記錄 LdapEntryUuid 且 PasswordChangedAt 不為空")]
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
        Assert.NotNull(member.PasswordChangedAt);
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

    [Then("資料庫不應存在 role 為 {string} 且 Email 為 {string} 的會員")]
    public async Task Then檢查資料庫無特定角色會員(string role, string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var exists = await db.Members.AsNoTracking().AnyAsync(m => m.Role == role && m.Email.ToLower() == email.ToLower());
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

    [Then("應有 1 筆 {string} 稽核紀錄，操作者為 {string}、對象為該佔用者且 details 含原 Email {string}、authSource {string} 與 reason {string}")]
    public async Task Then檢查EmailVoid稽核(string action, string actorEmail, string originalEmail, string authSource, string reason)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var actor = await db.Members.AsNoTracking().SingleAsync(m => m.Email == actorEmail);
        var logs = await this.QueryAuditLogsAsync(db, action, this._occupierId!.Value.ToString());
        var row = Assert.Single(logs);
        Assert.Equal(actor.Id, row.ActorMemberId);
        Assert.Contains(originalEmail, row.DetailsJson);
        Assert.Contains($"\"authSource\": \"{authSource}\"", row.DetailsJson);
        Assert.Contains(reason, row.DetailsJson);
    }

    [Then("稽核紀錄不應有 {string}")]
    public async Task Then檢查無稽核(string action)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var logs = await this.QueryAuditLogsAsync(db, action, null);
        Assert.Empty(logs);
    }

    [Then("寄信佇列與應用程式日誌皆不應包含臨時密碼與目前密碼")]
    public async Task Then檢查無臨時密碼信件與日誌()
    {
        Assert.False(string.IsNullOrWhiteSpace(this._temporaryPassword));
        var logsSnapshot = testBase.Factory.Logs.ToList();
        Assert.DoesNotContain(logsSnapshot, log => log.Message.Contains(this._temporaryPassword!, StringComparison.Ordinal));
        Assert.DoesNotContain(logsSnapshot, log => log.Message.Contains(Password, StringComparison.Ordinal));
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.Body.Contains(this._temporaryPassword!) || m.Body.Contains(Password)));
    }

    [Then("409 錯誤類型應為 {string}")]
    public void Then檢查409錯誤類型(string expectedType)
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.Equal(expectedType, doc.RootElement.GetProperty("type").GetString());
    }

    [Then("409 回應不應包含佔用者欄位")]
    public void Then檢查409不含佔用者()
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        var root = doc.RootElement;
        Assert.False(root.TryGetProperty("memberId", out _));
        Assert.False(root.TryGetProperty("emailVerified", out _));
    }

    [Then("409 回應應包含佔用者 {string} 的 memberId、memberStatus {string}、role {string} 與 emailVerified {word}")]
    public async Task Then檢查409佔用者資訊(string occupierEmail, string status, string role, string verifiedStr)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var occupier = await db.Members.AsNoTracking().SingleAsync(m => m.Email == occupierEmail);
        using var doc = JsonDocument.Parse(this._lastBody);
        var root = doc.RootElement;
        Assert.Equal(occupier.Id.ToString(), root.GetProperty("memberId").GetString());
        Assert.Equal(status, root.GetProperty("memberStatus").GetString());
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

    [Then("該佔用者的 Email 應仍為 {string} 且 SecurityStamp 未變")]
    public async Task Then檢查佔用者Email與Stamp未變(string expectedEmail)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Id == this._occupierId!.Value);
        Assert.Equal(expectedEmail, m.Email);
        Assert.Equal(this._occupierSecurityStampBefore, m.SecurityStamp);
    }

    [Then("該佔用者的 Email 應變為 {string} 且狀態仍為 {string}")]
    public async Task Then檢查佔用者已作廢(string _, string statusStr)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Id == this._occupierId!.Value);
        Assert.Equal($"{m.Id}@void.invalid", m.Email);
        Assert.Equal(Enum.Parse<MemberStatus>(statusStr), m.Status);
    }

    [Then("該佔用者的 SecurityStamp 應已刷新且未用驗證權杖、Email 驗證碼與信任裝置皆已作廢")]
    public async Task Then檢查Stamp與權杖與裝置作廢()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Id == this._occupierId!.Value);
        Assert.NotEqual(this._occupierSecurityStampBefore, m.SecurityStamp);
        Assert.Empty(await db.VerificationTokens.AsNoTracking().Where(t => t.MemberId == this._occupierId!.Value && t.UsedAt == null).ToListAsync());
        Assert.Empty(await db.EmailOtps.AsNoTracking().Where(o => o.MemberId == this._occupierId!.Value && o.UsedAt == null).ToListAsync());
        Assert.Equal(0, await db.TrustedDevices.AsNoTracking().CountAsync(d => d.MemberId == this._occupierId!.Value));
    }

    [Then("持該佔用者舊驗證權杖呼叫驗證 Email API 應失敗（{int} {word}）")]
    public async Task Then舊驗證權杖應失敗(int expectedStatus, string errorSlug)
    {
        var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/verify-email", new { verificationToken = this._occupierVerificationToken });
        Assert.Equal((HttpStatusCode)expectedStatus, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains($"https://auth.1111.com.tw/errors/{errorSlug}", body);
    }

    [Then("寄信佇列不應存在寄給 {string} 的作廢通知信")]
    public async Task Then無作廢通知信(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.ToEmail == email));
    }

    [Then("該佔用者原有的 Session 與第三方授權／Token 應已撤銷")]
    public async Task Then佔用者Session與Token撤銷()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var activeSessions = await db.Sessions.AsNoTracking()
            .Where(s => s.MemberId == this._occupierId!.Value && s.RevokedAt == null)
            .CountAsync();
        Assert.Equal(0, activeSessions);

        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var authCount = 0;
        await foreach (var auth in authorizations.FindBySubjectAsync(this._occupierId!.Value.ToString()))
        {
            authCount++;
            Assert.Equal(Statuses.Revoked, await authorizations.GetStatusAsync(auth));
        }

        var tokenCount = 0;
        await foreach (var tok in tokens.FindBySubjectAsync(this._occupierId!.Value.ToString()))
        {
            tokenCount++;
            Assert.Equal(Statuses.Revoked, await tokens.GetStatusAsync(tok));
        }

        Assert.True(authCount > 0);
        Assert.True(tokenCount > 0);
    }

    [Then("該佔用者仍可使用 Google 社群登入原帳號，且 profile 顯示 {string} 與未驗證")]
    public async Task Then仍可社群登入原帳號(string _)
    {
        await this.StartSocialSignupFlowAsync(this._occupierSubject!, $"{this._occupierId!.Value}@void.invalid", false);
        var profileReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        profileReq.Headers.Add("Cookie", this._socialCookies!);
        var profileRes = await testBase.Client.SendAsync(profileReq);
        Assert.Equal(HttpStatusCode.OK, profileRes.StatusCode);
        using var doc = JsonDocument.Parse(await profileRes.Content.ReadAsStringAsync());
        Assert.Equal(this._occupierId!.Value.ToString(), doc.RootElement.GetProperty("id").GetString());
        Assert.Equal($"{this._occupierId!.Value}@void.invalid", doc.RootElement.GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("emailVerifiedAt").ValueKind);
    }

    [Then("等待中的 Email 驗證請求應失敗")]
    public async Task Then等待中驗證失敗()
    {
        Assert.NotNull(this._pendingVerifyTask);
        var res = await this._pendingVerifyTask!;
        Assert.False(res.IsSuccessStatusCode);
    }

    [Then("該佔用者的 EmailVerifiedAt 應仍為空")]
    public async Task Then佔用者EmailVerifiedAt仍為空()
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.AsNoTracking().SingleAsync(x => x.Id == this._occupierId!.Value);
        Assert.Null(m.EmailVerifiedAt);
    }

    [Then("等待中的請求應完成")]
    public async Task Then等待中請求完成()
    {
        Assert.NotNull(this._pendingVerifyTask);
        var res = await this._pendingVerifyTask!;
        Assert.True(res.IsSuccessStatusCode);
    }

    [Then("寄信佇列不應存在寄給 {string} 且主旨為 {string} 的信件")]
    public async Task Then無特定主旨信件(string email, string subject)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.ToEmail == email && m.Subject == subject));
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

    [Then("回應狀態碼應為 5xx 且內容不含臨時密碼")]
    public void Then檢查5xx不含臨時密碼()
    {
        Assert.NotNull(testBase.LastResponse);
        var code = (int)testBase.LastResponse!.StatusCode;
        Assert.InRange(code, 500, 599);
        Assert.DoesNotContain("temporaryPassword", this._lastBody, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Helpers ----

    private async Task SendAndCaptureAsync(HttpRequestMessage req)
    {
        var res = await testBase.SendAndRecordAsync(req, this._overrideClient);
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
        var stamp = Guid.NewGuid().ToString("N");
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = email,
            Status = status,
            Role = role,
            AuthSource = AuthSources.Database,
            SecurityStamp = stamp,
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
        this._users[email] = (member.Id, password ?? string.Empty, stamp);
        this._occupierSecurityStampBefore = stamp;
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

    private async Task<string> LoginWithSecondFactorAsync(string email, string password)
    {
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(30));
        using var login = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password, returnUrl = (string?)null });
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
        var challengeToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeToken").GetString();
        using var second = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login/two-factor",
            new { challengeToken, code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow()), trustDevice = false });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        return second.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
    }

    private async Task<string> CreateSimpleCookieAsync(string email, string password)
    {
        var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return res.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
    }

    private async Task<string> StartSocialSignupFlowAsync(string subject, string? email, bool emailVerified)
    {
        testBase.Factory.FakeIdp.User = new FakeUser(subject, email, emailVerified, "Social User");
        using var noRedirectClient = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var loginRes = await noRedirectClient.GetAsync("/api/v1/auth/external/google/login?returnUrl=https://member.1111.com.tw/");
        Assert.Equal(HttpStatusCode.Redirect, loginRes.StatusCode);
        var correlationCookies = string.Join("; ", loginRes.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        var callbackUri = testBase.Factory.FakeIdp.Authorize(loginRes.Headers.Location!);
        var cbReq = new HttpRequestMessage(HttpMethod.Get, callbackUri.PathAndQuery);
        cbReq.Headers.Add("Cookie", correlationCookies);
        var cbRes = await noRedirectClient.SendAsync(cbReq);
        Assert.Equal(HttpStatusCode.Redirect, cbRes.StatusCode);

        this._socialRedirectLocation = cbRes.Headers.Location?.ToString();
        this._socialCookies = cbRes.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? string.Join("; ", setCookies.Select(c => c.Split(';')[0]))
            : string.Empty;
        return this._socialCookies;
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
