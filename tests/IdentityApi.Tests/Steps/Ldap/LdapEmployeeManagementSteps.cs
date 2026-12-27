extern alias admin;
extern alias developer;

using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapEmployeeManagementSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap,
    ScenarioContext scenarioContext)
{
    private const string ResetPasswordEndpoint = "/api/v1/admin/employees/password-resets";
    private const string ChangeEmailEndpoint = "/api/v1/admin/employees/email-changes";
    private const string SuspendEndpoint = "/api/v1/admin/members/suspensions";
    private const string ReinstateEndpoint = "/api/v1/admin/members/reinstatements";
    private const string Password = "P@ssw0rd2026!";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    private readonly string _databaseName = $"ldap_mgmt_{Guid.NewGuid():N}";
    private string? _connectionString;
    private readonly Dictionary<string, (Guid Id, string Password, string? SecurityStamp)> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _employeeStampsBefore = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> _employeeSessionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset?> _employeeChangedAtBefore = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, (string ClientId, string RefreshToken)> _refreshTokens = new();
    private Guid? _lastTargetEmployeeId;
    private Guid? _occupierId;
    private string? _temporaryPassword;
    private string _lastBody = string.Empty;

    [Given("全新隔離環境啟動的測試伺服器與 OpenLDAP")]
    public async Task Given隔離環境與OpenLdap()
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
            await idDb.Database.MigrateAsync();
        await using (var authDb = new AuthServerDbContext(new DbContextOptionsBuilder<AuthServerDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().UseOpenIddict().Options))
            await authDb.Database.MigrateAsync();
        await using (var admDb = new AdminApiDbContext(new DbContextOptionsBuilder<AdminApiDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().Options))
            await admDb.Database.MigrateAsync();
        await using (var devDb = new DeveloperApiDbContext(new DbContextOptionsBuilder<DeveloperApiDbContext>().UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable)).UseSnakeCaseNamingConvention().Options))
            await devDb.Database.MigrateAsync();

        await testBase.StartAsync(factory => ldap.ApplyLdapSettings(factory), this._connectionString);
    }

    [AfterScenario("ldap-employee-mgmt")]
    public async Task CleanupAsync()
    {
        if (this._connectionString is null) return;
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

    [Given("隔離環境已建立超級管理員 {string}，密碼為 {string}")]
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

    [Given("隔離環境已存在 Active LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public async Task GivenActive員工(string email, string password)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: false);
        this._users[email] = (memberId, password, null);
        this._employeeChangedAtBefore[email] = changedAt;
        this._lastTargetEmployeeId = memberId;
    }

    [Given("隔離環境已存在 Active LDAP 來源管理員 {string}，LDAP 密碼為 {string}")]
    public async Task GivenActiveLdapAdmin(string email, string password)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: true, role: MemberRoles.Admin);
        this._users[email] = (memberId, password, null);
        this._employeeChangedAtBefore[email] = changedAt;
        this._lastTargetEmployeeId = memberId;
    }

    [Given("隔離環境已存在 Active 且已驗證的 LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public async Task GivenVerified員工(string email, string password)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: true);
        this._users[email] = (memberId, password, null);
        this._employeeChangedAtBefore[email] = changedAt;
        this._lastTargetEmployeeId = memberId;
    }

    [Given("隔離環境已存在 Suspended LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public async Task GivenSuspended員工(string email, string password)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, status: MemberStatus.Suspended);
        var dn = $"uid={memberId:D},{LdapServer.People}";
        await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: 20000101000000Z\n");
        this._users[email] = (memberId, password, null);
        this._employeeChangedAtBefore[email] = changedAt;
        this._lastTargetEmployeeId = memberId;
    }

    [Given("隔離環境已存在 Active 一般資料庫會員 {string}，密碼為 {string}")]
    public async Task GivenDbMember(string email, string password)
    {
        var id = await this.SeedDatabaseUserAsync(email, password, MemberStatus.Active, MemberRoles.Member, verified: true);
        this._users[email] = (id, password, null);
    }

    [Given("隔離環境已存在 Pending 未驗證一般帳號 {string}，密碼為 {string}")]
    [Given("隔離環境已存在 Pending 未驗證一般帳號 {string}，密碼為 {string} 且持有未用權杖")]
    public async Task GivenPendingMember(string email, string password)
    {
        var id = await this.SeedDatabaseUserAsync(email, password, MemberStatus.Pending, MemberRoles.Member, verified: false);
        this._occupierId = id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = id,
            TokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))),
            Purpose = VerificationTokenPurpose.EmailVerification,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    [Given("隔離環境已移除 audit_logs 資料表")]
    public async Task GivenAuditLogsRemoved()
    {
        await using var db = this.CreateAdminDbContext();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS audit_logs CASCADE;");
    }

    [Given("隔離環境資料庫設定在刪除信任裝置時失敗")]
    public async Task Given刪除信任裝置失敗()
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE FUNCTION fail_trusted_device_delete() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'simulated database error';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_fail_trusted_device_delete
            BEFORE DELETE ON trusted_devices
            FOR EACH STATEMENT EXECUTE FUNCTION fail_trusted_device_delete();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("隔離環境資料庫設定在寫入 {string} 稽核時失敗")]
    public async Task GivenAuditInsert失敗(string action)
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE FUNCTION fail_employee_management_audit() RETURNS trigger AS $$
            BEGIN
                IF NEW.action = '{action}' THEN
                    RAISE EXCEPTION 'simulated audit failure';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_fail_employee_management_audit
            BEFORE INSERT ON audit_logs
            FOR EACH ROW EXECUTE FUNCTION fail_employee_management_audit();
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Then("隔離環境原佔用者的 Email 應仍為 {string}")]
    public async Task Then原佔用者Email(string email)
    {
        Assert.NotNull(this._occupierId);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var occupier = await db.Members.AsNoTracking().SingleAsync(m => m.Id == this._occupierId!.Value);
        Assert.Equal(email, occupier.Email);
    }

    private AdminApiDbContext CreateAdminDbContext() =>
        new(new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options);

    [Given("隔離環境員工 {string} 已有登入 Session、信任裝置、未用權杖與登入失敗退避")]
    public Task Given員工有狀態與退避(string email) =>
        this.SeedEmployeeSessionTokensAsync(email, withBackoff: true, withRefreshToken: false);

    [Given("隔離環境員工 {string} 已有登入 Session、信任裝置、未用權杖、第三方 Refresh Token 與登入失敗退避")]
    public Task Given員工有狀態Refresh與退避(string email) =>
        this.SeedEmployeeSessionTokensAsync(email, withBackoff: true, withRefreshToken: true);

    [Given("隔離環境員工 {string} 已有登入 Session、信任裝置、未用權杖與第三方 Refresh Token")]
    public Task Given員工有狀態與Refresh(string email) =>
        this.SeedEmployeeSessionTokensAsync(email, withBackoff: false, withRefreshToken: true);

    private async Task SeedEmployeeSessionTokensAsync(string email, bool withBackoff, bool withRefreshToken)
    {
        var memberId = this._users[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = DateTimeOffset.UtcNow;
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        this._employeeStampsBefore[email] = member.SecurityStamp;

        var sid = Guid.NewGuid();
        this._employeeSessionIds[email] = sid;
        db.Sessions.Add(new Session { Id = sid, MemberId = memberId, CreatedAt = now, LastSeenAt = now });
        db.TrustedDevices.Add(new TrustedDevice
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))),
            CreatedAt = now,
            ExpiresAt = now.AddDays(30),
        });
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))),
            Purpose = VerificationTokenPurpose.PasswordReset,
            ExpiresAt = now.AddMinutes(15),
            CreatedAt = now,
        });
        if (withRefreshToken)
        {
            var rt = await SeedThirdPartyRefreshTokenAsync(testBase.Factory, scope.ServiceProvider, email, this._users[email].Password, memberId);
            this._refreshTokens[memberId] = rt;
        }

        if (withBackoff)
        {
            var accountKey = $"m:{memberId:N}";
            db.LoginBackoffs.Add(new LoginBackoff
            {
                AccountKey = accountKey,
                Ip = "127.0.0.1",
                FailedCount = 5,
                LastFailureAt = now,
                RetryAt = now.AddMinutes(5),
            });
            await db.Database.ExecuteSqlAsync(
                $"""
                 insert into login_throttles (account_key, failed_count, second_factor_failures, last_failure_at, disabled_at)
                 values ({accountKey}, 100, 0, {now}, {now})
                 on conflict (account_key) do update set failed_count = 100, last_failure_at = {now}, disabled_at = {now}
                 """);
        }
        await db.SaveChangesAsync();
    }

    internal static async Task<(string ClientId, string RefreshToken)> SeedThirdPartyRefreshTokenAsync(
        IdentityApiWebApplicationFactory factory,
        IServiceProvider sp,
        string email,
        string password,
        Guid memberId)
    {
        var apps = sp.GetRequiredService<IOpenIddictApplicationManager>();
        var clientId = $"rp-{Guid.NewGuid():N}";
        var redirectUri = "https://rp.example.com/cb";
        var app = await apps.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = ClientTypes.Public,
            DisplayName = "Third Party RP",
            RedirectUris = { new Uri(redirectUri) },
            Permissions =
            {
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code,
                Permissions.Scopes.Profile,
                Permissions.Scopes.Email,
                Permissions.Prefixes.Scope + "offline_access",
            },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        });
        var appId = (await apps.GetIdAsync(app))!;

        var authorizations = sp.GetRequiredService<IOpenIddictAuthorizationManager>();
        await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = appId,
            Subject = memberId.ToString(),
            Status = Statuses.Valid,
            Type = AuthorizationTypes.Permanent,
            Scopes = { "openid", "offline_access" },
        });

        var verifier = "verifier-1234567890123456789012345678901234567890123";
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var noRedirectClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://auth.1111.com.tw"), HandleCookies = true });
        var loginResp = await noRedirectClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginResp.EnsureSuccessStatusCode();

        var authUrl = $"/connect/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope=openid%20offline_access&state=st1&code_challenge={challenge}&code_challenge_method=S256";
        var authResp = await noRedirectClient.GetAsync(authUrl);
        Assert.Equal(HttpStatusCode.Found, authResp.StatusCode);
        var query = QueryHelpers.ParseQuery(authResp.Headers.Location!.Query);
        if (query.TryGetValue("consent_id", out var consentId))
        {
            var approveResp = await noRedirectClient.PostAsync(
                $"/api/v1/oauth/consent/{consentId}",
                new FormUrlEncodedContent([new("decision", "approve"), new("scope", "openid"), new("scope", "offline_access")]));
            Assert.Equal(HttpStatusCode.Found, approveResp.StatusCode);
            authResp = await noRedirectClient.GetAsync(approveResp.Headers.Location!.ToString());
            Assert.Equal(HttpStatusCode.Found, authResp.StatusCode);
            query = QueryHelpers.ParseQuery(authResp.Headers.Location!.Query);
        }

        Assert.True(query.TryGetValue("code", out var codeValues), $"預期授權碼，實際導向 {authResp.Headers.Location}");
        var code = codeValues.ToString();

        var tokenResp = await noRedirectClient.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
        }));
        tokenResp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync());
        return (clientId, doc.RootElement.GetProperty("refresh_token").GetString()!);
    }

    private static async Task<string> IssueAuthCookieAsync(IServiceProvider sp, Guid memberId, Guid sessionId)
    {
        var db = sp.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        var scheme = Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme;
        var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector("Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationMiddleware", scheme, "v2");
        var claims = new List<System.Security.Claims.Claim>
        {
            new("sub", member.Id.ToString()),
            new("AspNet.Identity.SecurityStamp", member.SecurityStamp),
            new("sid", sessionId.ToString("N")),
        };
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, scheme));
        var ticket = new Microsoft.AspNetCore.Authentication.AuthenticationTicket(principal, scheme);
        var protectedTicket = new Microsoft.AspNetCore.Authentication.TicketDataFormat(protector).Protect(ticket);
        return $".AspNetCore.Cookies={Uri.EscapeDataString(protectedTicket)}";
    }

    // ---- When ----

    [When(@"^在隔離環境以 (.+) 呼叫員工管理端點 ""([^""]*)""$")]
    public async Task When呼叫員工管理端點(string caller, string endpointKind)
    {
        var targetId = this._lastTargetEmployeeId ?? Guid.NewGuid();
        var req = endpointKind switch
        {
            "重設密碼" => new HttpRequestMessage(HttpMethod.Post, ResetPasswordEndpoint)
            {
                Content = JsonContent.Create(new { memberId = targetId, currentPassword = Password }),
            },
            "修改 Email" => new HttpRequestMessage(HttpMethod.Post, ChangeEmailEndpoint)
            {
                Content = JsonContent.Create(new { memberId = targetId, newEmail = "changed@1111.com.tw", currentPassword = Password }),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(endpointKind), endpointKind),
        };

        switch (caller)
        {
            case "未帶任何憑證":
                break;
            case "超級管理員的 Session Cookie":
                var cookie = await this.LoginWithSecondFactorAsync("root@1111.com.tw", Password);
                req.Headers.Add("Cookie", cookie);
                break;
            case "一般會員的 Access Token":
                var memberId = await this.SeedDatabaseUserAsync("caller-m@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Member, true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(memberId, MemberRoles.Member));
                break;
            case "employee 的 Access Token":
                var (empId, _) = await ldap.CreateEmployeeAsync(testBase, "caller-e@1111.com.tw", "Ld@pPass2026!");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(empId, MemberRoles.Employee));
                break;
            case "admin 的 Access Token":
                var adminId = await this.SeedDatabaseUserAsync("caller-a@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Admin, true);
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
            case "已停權的超級管理員 Token":
                var suspSuperId = await this.SeedDatabaseUserAsync("caller-susp-super@1111.com.tw", Password, MemberStatus.Suspended, MemberRoles.SuperAdmin, true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.IssueAdminTokenAsync(suspSuperId, MemberRoles.SuperAdmin));
                break;
            case "Session 已撤銷的超級管理員 Token":
                var rId3 = this._users["root@1111.com.tw"].Id;
                var revokedSid = await this.CreateSessionAsync(rId3, revoked: true);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestJwtIssuer.Create(rId3, AuthScopes.AdminApi, sessionId: revokedSid.ToString("N"), role: MemberRoles.SuperAdmin));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caller), caller);
        }

        await this.SendAndCaptureAsync(req);
    }

    [When("隔離環境超級管理員 {string} 以密碼 {string} 建立員工 {string}，顯示名稱 {string}")]
    public Task When建立員工(string actorEmail, string password, string email, string displayName) =>
        this.SendAsSuperAdminAsync(actorEmail, "/api/v1/admin/employees", new { email, displayName, currentPassword = password });

    [When("超級管理員 {string} 以密碼 {string} 重設員工 {string} 的密碼")]
    [When("超級管理員 {string} 以密碼 {string} 重設會員 {string} 的密碼")]
    public async Task When重設員工密碼(string actorEmail, string password, string targetEmail)
    {
        var targetId = this._users[targetEmail].Id;
        this._lastTargetEmployeeId = targetId;
        await this.SendAsSuperAdminAsync(actorEmail, ResetPasswordEndpoint, new { memberId = targetId, currentPassword = password });
    }

    [When("超級管理員 {string} 以密碼 {string} 重設不存在會員的密碼")]
    public Task When重設不存在會員密碼(string actorEmail, string password) =>
        this.SendAsSuperAdminAsync(actorEmail, ResetPasswordEndpoint, new { memberId = Guid.NewGuid(), currentPassword = password });

    [When("超級管理員 {string} 連續輸錯密碼呼叫重設員工密碼端點 {string} 達退避上限")]
    public async Task When連續輸錯重設(string actorEmail, string targetEmail)
    {
        var targetId = this._users[targetEmail].Id;
        for (var i = 0; i < 6; i++)
        {
            await this.SendAsSuperAdminAsync(actorEmail, ResetPasswordEndpoint, new { memberId = targetId, currentPassword = $"Wrong{i}@2026!" });
            if (testBase.LastResponse!.StatusCode == HttpStatusCode.TooManyRequests) return;
        }
    }

    [When("超級管理員 {string} 連續輸錯密碼呼叫修改員工 Email 端點 {string} 達退避上限")]
    public async Task When連續輸錯改Email(string actorEmail, string targetEmail)
    {
        var targetId = this._users[targetEmail].Id;
        for (var i = 0; i < 6; i++)
        {
            await this.SendAsSuperAdminAsync(actorEmail, ChangeEmailEndpoint, new { memberId = targetId, newEmail = $"t{i}@1111.com.tw", currentPassword = $"Wrong{i}@2026!" });
            if (testBase.LastResponse!.StatusCode == HttpStatusCode.TooManyRequests) return;
        }
    }

    [When("超級管理員 {string} 以密碼 {string} 停權員工 {string}，原因為 {string}")]
    [When("超級管理員 {string} 以密碼 {string} 停權一般會員 {string}，原因為 {string}")]
    public async Task When停權員工(string actorEmail, string password, string targetEmail, string reason)
    {
        var targetId = this._users[targetEmail].Id;
        await this.SendAsSuperAdminAsync(actorEmail, SuspendEndpoint, new { memberId = targetId, currentPassword = password, reason });
    }

    [When("超級管理員 {string} 以密碼 {string} 復權員工 {string}")]
    [When("超級管理員 {string} 以密碼 {string} 復權一般會員 {string}")]
    public async Task When復權員工(string actorEmail, string password, string targetEmail)
    {
        var targetId = this._users[targetEmail].Id;
        await this.SendAsSuperAdminAsync(actorEmail, ReinstateEndpoint, new { memberId = targetId, currentPassword = password });
    }

    [When("超級管理員 {string} 以密碼 {string} 將員工 {string} 的 Email 改為 {string}")]
    [When("超級管理員 {string} 以密碼 {string} 將會員 {string} 的 Email 改為 {string}")]
    public async Task When修改員工Email(string actorEmail, string password, string targetEmail, string newEmail)
    {
        var targetId = this._users[targetEmail].Id;
        this._lastTargetEmployeeId = targetId;
        await this.SendAsSuperAdminAsync(actorEmail, ChangeEmailEndpoint, new { memberId = targetId, newEmail, currentPassword = password });
    }

    [When("超級管理員 {string} 以密碼 {string} 將員工 {string} 的 Email 改為 {string} 並作廢佔用者")]
    public async Task When修改員工Email並作廢(string actorEmail, string password, string targetEmail, string newEmail)
    {
        Assert.NotNull(this._occupierId);
        var targetId = this._users[targetEmail].Id;
        this._lastTargetEmployeeId = targetId;
        await this.SendAsSuperAdminAsync(actorEmail, ChangeEmailEndpoint, new
        {
            memberId = targetId,
            newEmail,
            currentPassword = password,
            releaseUnverifiedMemberId = this._occupierId,
        });
    }

    [When("超級管理員 {string} 以密碼 {string} 將員工 {string} 的 Email 改為 {string} 並強制指定作廢該已驗證會員")]
    public async Task When強制指定作廢已驗證(string actorEmail, string password, string targetEmail, string conflictEmail)
    {
        var targetId = this._users[targetEmail].Id;
        var occupierId = this._users[conflictEmail].Id;
        await this.SendAsSuperAdminAsync(actorEmail, ChangeEmailEndpoint, new
        {
            memberId = targetId,
            newEmail = conflictEmail,
            currentPassword = password,
            releaseUnverifiedMemberId = occupierId,
        });
    }

    [When("隔離環境停止 OpenLDAP 服務")]
    public Task When停止OpenLdap() => ldap.Server.StopAsync();

    [When("在隔離環境以 {string} 與重設後的臨時密碼呼叫登入 API")]
    public async Task When以臨時密碼登入(string email)
    {
        Assert.False(string.IsNullOrWhiteSpace(this._temporaryPassword));
        await this.SendAndCaptureAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password = this._temporaryPassword }),
        });
    }

    [When("在隔離環境以 Email {string} 與密碼 {string} 呼叫登入 API")]
    public Task When以帳密登入(string email, string password) =>
        this.SendAndCaptureAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password }),
        });

    // ---- Then ----

    [Then("隔離環境回應狀態碼應為 {int}")]
    public void Then狀態碼(int statusCode)
    {
        Assert.NotNull(testBase.LastResponse);
        Assert.Equal((HttpStatusCode)statusCode, testBase.LastResponse!.StatusCode);
    }

    [Then("隔離環境回應應為 Problem Details")]
    public void ThenProblemDetails() =>
        Assert.Equal("application/problem+json", testBase.LastResponse!.Content.Headers.ContentType?.MediaType);

    [Then("隔離環境錯誤類型應為 {string}")]
    public void Then錯誤類型(string expectedType)
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.Equal(expectedType, doc.RootElement.GetProperty("type").GetString());
    }

    [Then("隔離環境回應標頭應包含 Cache-Control {string}")]
    public void ThenCacheControl(string expected) =>
        Assert.True(testBase.LastResponse!.Headers.CacheControl?.NoStore ?? false, $"預期 Cache-Control 含 {expected}");

    [Then("隔離環境重設密碼回應應包含非空臨時密碼")]
    public void Then檢查臨時密碼()
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        var temp = doc.RootElement.GetProperty("temporaryPassword").GetString();
        Assert.False(string.IsNullOrWhiteSpace(temp));
        this._temporaryPassword = temp;
    }

    [Then("隔離環境員工 {string} 仍應以原密碼 {string} 向 OpenLDAP bind 成功且 mail 未變")]
    public async Task Then原密碼Bind且Mail未變(string email, string password)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        using var conn = ldap.Server.Bind(dn, password);
        var mails = await ldap.Server.AdminReadAsync(dn, "mail");
        Assert.Single(mails);
        Assert.Equal(email, mails[0]);
    }

    [Then("隔離環境應無 {string} 與 {string} 稽核紀錄")]
    public async Task Then無兩種稽核(string action1, string action2)
    {
        await using var db = this.CreateAdminDbContext();
        Assert.False(await db.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action1 || l.Action == action2));
    }

    [Then("隔離環境員工 {string} 的 Session、信任裝置、未用權杖、第三方 Refresh Token 與登入退避應已清除且 SecurityStamp 已輪替")]
    public async Task Then檢查清除與輪替含Refresh(string email)
    {
        var memberId = this._users[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);

        Assert.NotEqual(this._employeeStampsBefore[email], member.SecurityStamp);
        Assert.All(await db.Sessions.AsNoTracking().Where(s => s.MemberId == memberId).ToListAsync(), s => Assert.NotNull(s.RevokedAt));
        Assert.Empty(await db.TrustedDevices.AsNoTracking().Where(d => d.MemberId == memberId).ToListAsync());
        Assert.All(await db.VerificationTokens.AsNoTracking().Where(t => t.MemberId == memberId).ToListAsync(), t => Assert.NotNull(t.UsedAt));
        var throttle = await db.LoginThrottles.AsNoTracking().SingleOrDefaultAsync(t => t.AccountKey == $"m:{memberId:N}");
        Assert.True(throttle is null || throttle.DisabledAt is null);
        Assert.Empty(await db.LoginBackoffs.AsNoTracking().Where(b => b.AccountKey == $"m:{memberId:N}").ToListAsync());

        await this.AssertRefreshTokensRevokedAsync(scope.ServiceProvider, memberId);
    }

    private async Task AssertRefreshTokensRevokedAsync(IServiceProvider sp, Guid memberId)
    {
        var tokens = sp.GetRequiredService<IOpenIddictTokenManager>();
        var count = 0;
        await foreach (var tok in tokens.FindBySubjectAsync(memberId.ToString()))
        {
            count++;
            Assert.Equal(Statuses.Revoked, await tokens.GetStatusAsync(tok));
        }
        Assert.True(count > 0, "預期應有至少一筆第三方 Token 被撤銷");

        if (this._refreshTokens.TryGetValue(memberId, out var rt))
        {
            var resp = await testBase.Client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = rt.ClientId,
                ["refresh_token"] = rt.RefreshToken,
            }));
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }
    }

    [Then("隔離環境 OpenLDAP 中 {string} 的 pwdReset 應為 TRUE")]
    public async Task Then檢查PwdReset(string email)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        var values = await ldap.Server.AdminReadAsync(dn, "pwdReset");
        Assert.Contains("TRUE", values, StringComparer.OrdinalIgnoreCase);
    }

    [Then("隔離環境應有 {int} 筆 {string} 稽核紀錄，操作者為 {string}、對象為 {string}、authSource 為 {string} 且不含密碼")]
    public Task Then檢查稽核依Email(int count, string action, string actorEmail, string targetEmail, string authSource) =>
        this.AssertAuditLogAsync(count, action, this._users[actorEmail].Id, this._users[targetEmail].Id.ToString("D"), authSource);

    [Then("隔離環境應有 {int} 筆 {string} 稽核紀錄，操作者為 {string}、對象為該員工、authSource 為 {string} 且不含密碼與新舊 Email {string}、{string}")]
    public async Task Then檢查改Email稽核不含Email(int count, string action, string actorEmail, string authSource, string oldEmail, string newEmail)
    {
        Assert.NotNull(this._lastTargetEmployeeId);
        await this.AssertAuditLogAsync(count, action, this._users[actorEmail].Id, this._lastTargetEmployeeId!.Value.ToString("D"), authSource);
        await using var db = this.CreateAdminDbContext();
        var logs = await db.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == this._lastTargetEmployeeId!.Value.ToString("D")).ToListAsync();
        foreach (var log in logs)
        {
            Assert.DoesNotContain(oldEmail, log.DetailsJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(newEmail, log.DetailsJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Then("隔離環境應有 {int} 筆 {string} 稽核紀錄，reason 為 {string}")]
    public async Task Then檢查EmailVoid稽核(int count, string action, string expectedReason)
    {
        Assert.NotNull(this._occupierId);
        await using var db = this.CreateAdminDbContext();
        var logs = await db.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == this._occupierId!.Value.ToString("D")).ToListAsync();
        Assert.Equal(count, logs.Count);
        using var doc = JsonDocument.Parse(logs[0].DetailsJson!);
        Assert.Equal(expectedReason, doc.RootElement.GetProperty("reason").GetString());
    }

    private async Task AssertAuditLogAsync(int count, string action, Guid expectedActorId, string targetId, string expectedAuthSource)
    {
        await using var db = this.CreateAdminDbContext();
        var logs = await db.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == targetId).ToListAsync();
        Assert.Equal(count, logs.Count);
        foreach (var log in logs)
        {
            Assert.Equal(expectedActorId, log.ActorMemberId);
            Assert.DoesNotContain(Password, log.DetailsJson ?? string.Empty);
            if (!string.IsNullOrEmpty(this._temporaryPassword))
            {
                Assert.DoesNotContain(this._temporaryPassword, log.DetailsJson ?? string.Empty);
            }
            using var doc = JsonDocument.Parse(log.DetailsJson!);
            Assert.Equal(expectedAuthSource, doc.RootElement.GetProperty("authSource").GetString());
        }
    }

    [Then("隔離環境寄信佇列應有給 {string} 的重設通知信且不含臨時密碼")]
    public async Task Then檢查重設通知信(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msgs = await db.OutboxMessages.AsNoTracking().Where(m => m.ToEmail == email).ToListAsync();
        Assert.NotEmpty(msgs);
        if (!string.IsNullOrEmpty(this._temporaryPassword))
        {
            Assert.All(msgs, m => Assert.DoesNotContain(this._temporaryPassword, m.Body));
        }
    }

    [Then("隔離環境員工 {string} 在資料庫的狀態應維持 {string}")]
    public async Task Then檢查資料庫狀態(string email, string expectedStatus)
    {
        var memberId = this._users[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        Assert.Equal(Enum.Parse<MemberStatus>(expectedStatus), member.Status);
    }

    [Then("隔離環境 OpenLDAP 中 {string} 仍應有 pwdEndTime 且 pwdReset 為 TRUE")]
    public async Task Then檢查Suspended重設後屬性(string email)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        Assert.NotEmpty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
        Assert.Contains("TRUE", await ldap.Server.AdminReadAsync(dn, "pwdReset"), StringComparer.OrdinalIgnoreCase);
    }

    [Then("隔離環境員工 {string} 的所有資料庫狀態、退避、通知信與 PasswordChangedAt 應完全未變且無 {string} 稽核")]
    public async Task Then檢查503完全未變(string email, string action)
    {
        var memberId = this._users[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        Assert.Equal(this._employeeStampsBefore[email], member.SecurityStamp);
        Assert.Equal(this._employeeChangedAtBefore[email], member.PasswordChangedAt);

        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == this._employeeSessionIds[email]);
        Assert.Null(session.RevokedAt);
        Assert.NotEmpty(await db.TrustedDevices.AsNoTracking().Where(d => d.MemberId == memberId).ToListAsync());
        Assert.All(await db.VerificationTokens.AsNoTracking().Where(t => t.MemberId == memberId).ToListAsync(), t => Assert.Null(t.UsedAt));
        Assert.NotEmpty(await db.LoginBackoffs.AsNoTracking().Where(b => b.AccountKey == $"m:{memberId:N}").ToListAsync());
        var throttle = await db.LoginThrottles.AsNoTracking().SingleOrDefaultAsync(t => t.AccountKey == $"m:{memberId:N}");
        Assert.NotNull(throttle?.DisabledAt);
        Assert.Empty(await db.OutboxMessages.AsNoTracking().Where(m => m.ToEmail == email).ToListAsync());

        await using var admDb = this.CreateAdminDbContext();
        Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action && l.TargetId == memberId.ToString("D")));
    }

    [Then("隔離環境應無針對 {string} 的 {string} 稽核與復權通知信")]
    public async Task Then無復權稽核與通知信(string email, string action)
    {
        var memberId = this._users[email].Id;
        await using var admDb = this.CreateAdminDbContext();
        Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action && l.TargetId == memberId.ToString("D")));
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var idDb = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Empty(await idDb.OutboxMessages.AsNoTracking().Where(m => m.ToEmail == email && m.Subject == MemberSuspensionHandler.ReinstatedSubject).ToListAsync());
    }

    [Then("隔離環境針對 {string} 的 {string} 稽核 details 應包含 authSource {string}")]
    public async Task ThenLdap稽核Details含AuthSource(string email, string action, string expectedAuthSource)
    {
        var memberId = this._users[email].Id.ToString("D");
        await using var admDb = this.CreateAdminDbContext();
        var logs = await admDb.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == memberId).ToListAsync();
        Assert.Single(logs);
        using var doc = JsonDocument.Parse(logs[0].DetailsJson!);
        Assert.True(doc.RootElement.TryGetProperty("authSource", out var authSourceProp), $"稽核 {action} 的 details 缺少 authSource 欄位");
        Assert.Equal(expectedAuthSource, authSourceProp.GetString());
    }

    [Then("隔離環境回應的 directorySynced 應為 true")]
    public void ThenDirectorySyncedTrue() => this.AssertDirectorySynced(true);

    [Then("隔離環境回應的 directorySynced 應為 false")]
    public void ThenDirectorySyncedFalse() => this.AssertDirectorySynced(false);

    private void AssertDirectorySynced(bool expected)
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.True(doc.RootElement.TryGetProperty("directorySynced", out var prop), "回應缺少 directorySynced 欄位");
        Assert.Equal(expected, prop.GetBoolean());
    }

    [Then("隔離環境 OpenLDAP 中 {string} 應有 pwdEndTime")]
    public async Task Then檢查有PwdEndTime(string email)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        Assert.NotEmpty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
    }

    [Then("隔離環境 OpenLDAP 中 {string} 不應有 pwdEndTime")]
    public async Task Then檢查無PwdEndTime(string email)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        Assert.Empty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
    }

    [Then("以 {string} 與密碼 {string} 直接向隔離環境 OpenLDAP bind 應因帳密錯誤 {int} 失敗")]
    public void ThenBind49失敗(string email, string password, int errorCode)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        var ex = Assert.Throws<LdapException>(() =>
        {
            using var conn = ldap.Server.Bind(dn, password);
        });
        Assert.Equal(errorCode, ex.ErrorCode);
    }

    [Then("以 {string} 與密碼 {string} 直接向隔離環境 OpenLDAP bind 應成功")]
    public void ThenBind成功(string email, string password)
    {
        var dn = $"uid={this._users[email].Id:D},{LdapServer.People}";
        using var conn = ldap.Server.Bind(dn, password);
    }

    [Then("隔離環境員工的新 Email {string} 應已寫入資料庫且 EmailVerifiedAt 為空")]
    public async Task Then檢查新Email(string newEmail)
    {
        Assert.NotNull(this._lastTargetEmployeeId);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == this._lastTargetEmployeeId!.Value);
        Assert.Equal(newEmail, member.Email);
        Assert.Null(member.EmailVerifiedAt);
    }

    [Then("隔離環境該員工的舊 Session、信任裝置、未用權杖與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替")]
    public async Task Then檢查改Email後撤銷()
    {
        Assert.NotNull(this._lastTargetEmployeeId);
        var memberId = this._lastTargetEmployeeId!.Value;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        Assert.NotEqual(this._employeeStampsBefore.Values.First(), member.SecurityStamp);
        Assert.All(await db.Sessions.AsNoTracking().Where(s => s.MemberId == memberId).ToListAsync(), s => Assert.NotNull(s.RevokedAt));
        Assert.Empty(await db.TrustedDevices.AsNoTracking().Where(d => d.MemberId == memberId).ToListAsync());
        Assert.All(await db.VerificationTokens.AsNoTracking().Where(t => t.MemberId == memberId).ToListAsync(), t => Assert.NotNull(t.UsedAt));
        await this.AssertRefreshTokensRevokedAsync(scope.ServiceProvider, memberId);
    }

    [Then("隔離環境 OpenLDAP 中該員工的 mail 應為 {string}")]
    public async Task Then檢查LdapMail(string expectedMail)
    {
        Assert.NotNull(this._lastTargetEmployeeId);
        var dn = $"uid={this._lastTargetEmployeeId!.Value:D},{LdapServer.People}";
        var mails = await ldap.Server.AdminReadAsync(dn, "mail");
        Assert.Single(mails);
        Assert.Equal(expectedMail, mails[0]);
    }

    [Then("隔離環境寄信佇列應同時有給 {string} 與 {string} 的通知信")]
    public async Task Then檢查新舊信箱通知(string oldEmail, string newEmail)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.ToEmail == oldEmail));
        Assert.True(await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.ToEmail == newEmail));
    }

    [Then("隔離環境 409 回應不應包含佔用者欄位")]
    public void ThenNoOccupier()
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.False(doc.RootElement.TryGetProperty("memberId", out _));
    }

    [Then("隔離環境 409 回應應包含佔用者欄位且 emailVerified 為 true")]
    public void ThenHasVerifiedOccupier()
    {
        using var doc = JsonDocument.Parse(this._lastBody);
        Assert.True(doc.RootElement.TryGetProperty("memberId", out _));
        Assert.True(doc.RootElement.GetProperty("emailVerified").GetBoolean());
    }

    [Then("隔離環境原佔用者的 Email 應已改為 {string} 保留網域、狀態維持 {string} 且未用權杖已失效")]
    public async Task Then檢查佔用者作廢(string suffix, string expectedStatus)
    {
        Assert.NotNull(this._occupierId);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var occupier = await db.Members.AsNoTracking().SingleAsync(m => m.Id == this._occupierId!.Value);
        Assert.EndsWith(suffix, occupier.Email, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Enum.Parse<MemberStatus>(expectedStatus), occupier.Status);
        Assert.All(await db.VerificationTokens.AsNoTracking().Where(t => t.MemberId == this._occupierId!.Value).ToListAsync(), t => Assert.NotNull(t.UsedAt));
    }

    // ---- Helpers ----

    private async Task SendAsSuperAdminAsync(string actorEmail, string url, object body)
    {
        var actorId = this._users[actorEmail].Id;
        var token = await this.IssueAdminTokenAsync(actorId, MemberRoles.SuperAdmin);
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await this.SendAndCaptureAsync(req);
    }

    private async Task SendAndCaptureAsync(HttpRequestMessage req)
    {
        testBase.LastResponse = await testBase.Client.SendAsync(req);
        this._lastBody = await testBase.LastResponse.Content.ReadAsStringAsync();
    }

    private async Task<Guid> SeedDatabaseUserAsync(string email, string password, MemberStatus status, string role, bool verified)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        var now = DateTimeOffset.UtcNow;
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = email.Split('@')[0],
            Status = status,
            Role = role,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = verified ? now : null,
            PasswordChangedAt = now,
            CreatedAt = now,
        };
        member.PasswordHash = hasher.HashPassword(member, password);
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member.Id;
    }

    private async Task<Guid> CreateSessionAsync(Guid memberId, bool revoked = false)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var session = new Session
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            CreatedAt = now,
            LastSeenAt = now,
            RevokedAt = revoked ? now : null,
        };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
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
}
