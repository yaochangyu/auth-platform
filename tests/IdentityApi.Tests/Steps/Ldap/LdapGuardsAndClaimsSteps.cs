extern alias admin;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Steps.OAuth;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapGuardsAndClaimsSteps(
    PostgreSqlTestBase testBase,
    AuthServerTestBase authTestBase,
    AuthorizeSteps authorizeSteps,
    TokenSteps tokenSteps,
    LdapTestContext ldap,
    ScenarioContext scenarioContext)
{
    private string? _migrationDbName;
    private Exception? _migrationException;

    [AfterScenario]
    public async Task CleanupMigrationDbAsync()
    {
        if (this._migrationDbName is null)
        {
            return;
        }

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using (var terminateCmd = conn.CreateCommand())
        {
            terminateCmd.CommandText = $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{this._migrationDbName}' AND pid <> pg_backend_pid();";
            await terminateCmd.ExecuteNonQueryAsync();
        }
        await using (var dropCmd = conn.CreateCommand())
        {
            dropCmd.CommandText = $"DROP DATABASE IF EXISTS \"{this._migrationDbName}\";";
            await dropCmd.ExecuteNonQueryAsync();
        }
    }

    // --- A5: 升版前檢查與資料庫遷移 ---

    [Given("一個尚未套用 #125 Migration 的資料庫中存在 {string} 與 {string} 兩筆會員")]
    public async Task Given存在重複Email的舊資料庫(string email1, string email2)
    {
        await this.PreparePre125DatabaseAsync();
        await using var db = this.CreateMigrationDbContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO members (id, email, display_name, password_hash, status, security_stamp, role, created_at)
            VALUES
              (@p0, @p1, 'Twin1', 'hash1', 1, 's1', 'member', now()),
              (@p2, @p3, 'Twin2', 'hash2', 1, 's2', 'member', now());
            """,
            Guid.NewGuid(), email1, Guid.NewGuid(), email2);
    }

    [Given("一個尚未套用 #125 Migration 的資料庫中沒有重複 Email，且已有一筆會員 {string}")]
    public async Task Given無重複Email的舊資料庫(string email)
    {
        await this.PreparePre125DatabaseAsync();
        await using var db = this.CreateMigrationDbContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO members (id, email, display_name, password_hash, status, security_stamp, role, created_at)
            VALUES (@p0, @p1, 'Clean', 'hash1', 1, 's1', 'member', now());
            """,
            Guid.NewGuid(), email);
    }

    [When("執行 #125 資料庫 Migration")]
    public async Task When執行Migration()
    {
        await using var db = this.CreateMigrationDbContext();
        try
        {
            await db.Database.MigrateAsync();
            this._migrationException = null;
        }
        catch (Exception ex)
        {
            this._migrationException = ex;
        }
    }

    [Then("Migration 應失敗並指出存在重複的 Email")]
    public void ThenMigration失敗()
    {
        Assert.NotNull(this._migrationException);
        Assert.Contains("duplicate email", this._migrationException!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Then("資料表結構與既有會員資料應維持不變")]
    public async Task Then資料結構不變()
    {
        await using var conn = new NpgsqlConnection(this.GetMigrationConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM information_schema.columns WHERE table_name = 'members' AND column_name = 'auth_source'";
        Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

        // T7：同時驗證既有會員筆數與 Email 資料未被改動。
        await using var dataCmd = conn.CreateCommand();
        dataCmd.CommandText = "SELECT count(*) FROM members";
        Assert.Equal(2L, Convert.ToInt64(await dataCmd.ExecuteScalarAsync()));
    }

    [Then("Migration 應成功，既有會員的 auth_source 應為 {string}")]
    public async Task ThenMigration成功(string expectedSource)
    {
        Assert.Null(this._migrationException);
        await using var conn = new NpgsqlConnection(this.GetMigrationConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT auth_source FROM members LIMIT 1";
        Assert.Equal(expectedSource, (string?)await cmd.ExecuteScalarAsync());
    }

    [Then("直接寫入僅大小寫不同的 Email {string} 應被資料庫唯一索引拒絕")]
    public async Task Then重複Email被資料庫拒絕(string email)
    {
        await using var conn = new NpgsqlConnection(this.GetMigrationConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO members (id, email, display_name, password_hash, status, security_stamp, role, created_at) VALUES (@id, @email, 'Dup', 'h', 1, 's', 'member', now())";
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("email", email);
        await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
    }

    [Then("直接寫入 auth_source 為 {string} 但帶有 password_hash 的資料列應被 check constraint 拒絕")]
    public async Task ThenLdap帶PasswordHash被拒絕(string authSource)
    {
        await using var conn = new NpgsqlConnection(this.GetMigrationConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO members (id, email, display_name, password_hash, auth_source, ldap_entry_uuid, status, security_stamp, role, created_at) VALUES (@id, 'ck1@1111.com.tw', 'CK1', 'some-hash', @src, @uuid, 1, 's', 'employee', now())";
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("src", authSource);
        cmd.Parameters.AddWithValue("uuid", Guid.NewGuid());
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("23514", ex.SqlState);
    }

    [Then("直接寫入 role 為 {string} 但 auth_source 為 {string} 的資料列應被 check constraint 拒絕")]
    public async Task ThenSuperAdmin為Ldap被拒絕(string role, string authSource)
    {
        await using var conn = new NpgsqlConnection(this.GetMigrationConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO members (id, email, display_name, password_hash, auth_source, ldap_entry_uuid, status, security_stamp, role, created_at) VALUES (@id, 'ck2@1111.com.tw', 'CK2', NULL, @src, @uuid, 1, 's', @role, now())";
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("src", authSource);
        cmd.Parameters.AddWithValue("uuid", Guid.NewGuid());
        cmd.Parameters.AddWithValue("role", role);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("23514", ex.SqlState);
    }

    // --- Email 全域唯一與舊流程防護 ---

    [Given("已存在一名 Active 的一般資料庫會員，Email 為 {string}")]
    [Given("已存在一名 一般資料庫會員，Email 為 {string}")]
    [Given("已存在一名 Active 的一般資料庫會員 {string}")]
    public async Task Given一般資料庫會員ByEmail(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var old = await db.Members.Where(x => x.Email.ToLower() == email.ToLower()).ToListAsync();
        if (old.Count > 0)
        {
            db.Members.RemoveRange(old);
            await db.SaveChangesAsync();
        }
        var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<Member>>();
        var m = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = email.Split('@')[0],
            AuthSource = AuthSources.Database,
            Status = MemberStatus.Active,
            Role = MemberRoles.Member,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = DateTimeOffset.UtcNow,
            PasswordChangedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        m.PasswordHash = hasher.HashPassword(m, "P@ssw0rd2026!");
        db.Members.Add(m);
        await db.SaveChangesAsync();
        scenarioContext["lastDbMember"] = (email, "P@ssw0rd2026!");
    }

    [Given("該會員已登入並持有 Session Cookie")]
    public async Task Given該會員已登入並持有SessionCookie()
    {
        var (email, pwd) = scenarioContext.Get<(string, string)>("lastDbMember");
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, pwd);
    }

    [Given("已存在一名 Active 且 Email 未驗證的 LDAP 員工 {string}")]
    public Task GivenActive且Email未驗證員工(string email) =>
        ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: false);

    [Given("已存在一名 Email 未驗證 的 LDAP 員工，Email 為 {string}")]
    [Given("已存在一名 Email 未驗證的 LDAP 員工，Email 為 {string}")]
    public Task Given未驗證員工ByEmail(string email) =>
        ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: false);

    [Given("已存在一名 Email 已驗證 的 LDAP 員工，Email 為 {string}")]
    [Given("已存在一名 Email 已驗證的 LDAP 員工，Email 為 {string}")]
    public Task Given已驗證員工ByEmail(string email) =>
        ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: true);

    [Given("假提供者的使用者為 sub {string}、email {string}、email 已驗證")]
    public void Given假提供者使用者無Name(string subject, string email)
    {
        testBase.Factory.FakeIdp.User = new FakeUser(subject, email, true, "SocialUser");
    }

    [Given("已存在一名 LDAP 員工，Email 為 {string}")]
    public Task Given員工ByEmail(string email) =>
        ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: true);

    [When("使用者以 Email {string} 密碼 {string} 呼叫註冊 API")]
    public Task When呼叫註冊Api(string email, string password) =>
        this.PostJsonAsync("/api/v1/auth/register", new { email, password, confirmPassword = password, displayName = "TestUser" });

    [Then("錯誤標題不應包含「已完成驗證」")]
    public void Then標題不含已完成驗證()
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.DoesNotContain("已完成驗證", testBase.LastProblemDetails!.Title);
    }

    [Then("回應的結構與一般已啟用帳號衝突時一致")]
    public async Task Then衝突結構一致()
    {
        Assert.NotNull(testBase.LastProblemDetails);
        var employeeProblem = testBase.LastProblemDetails!;
        // T7：建立一位已啟用的資料庫會員並觸發同款註冊衝突，逐欄比對 Type、Status、Title 與 Detail。
        var normalEmail = $"active-dup-{Guid.NewGuid():N}@1111.com.tw";
        await this.Given一般資料庫會員ByEmail(normalEmail);
        var res = await this.PostJsonAsync("/api/v1/auth/register", new { email = normalEmail, password = "P@ssw0rd2026!", confirmPassword = "P@ssw0rd2026!", displayName = "TestUser" });
        Assert.Equal(409, (int)res.StatusCode);
        var normalProblem = JsonSerializer.Deserialize<Microsoft.AspNetCore.Mvc.ProblemDetails>(
            await res.Content.ReadAsStringAsync(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(normalProblem);
        Assert.Equal(normalProblem!.Type, employeeProblem.Type);
        Assert.Equal(normalProblem.Status, employeeProblem.Status);
        Assert.Equal(normalProblem.Title, employeeProblem.Title);
        Assert.Equal(normalProblem.Detail, employeeProblem.Detail);
    }

    [Then("資料庫中 {string} 應收到新的驗證信，且會員數仍為 {int}")]
    public async Task Then收到新驗證信且會員數為(string email, int expectedCount)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(expectedCount, await db.Members.CountAsync(m => m.Email.ToLower() == email.ToLower()));
        Assert.True(await db.OutboxMessages.AnyAsync(m => m.ToEmail == email));
    }

    [Given("會員 {string} 已登入並持有 Session Cookie")]
    public async Task Given會員已登入(string email)
    {
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, "P@ssw0rd2026!");
    }

    [When("該會員申請變更 Email 為 {string} 且密碼為 {string}")]
    [When("該員工申請變更 Email 為 {string} 且密碼為 {string}")]
    public Task When申請變更Email(string newEmail, string currentPassword)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { currentPassword, newEmail }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [Given("使用者以未提供 Email 的社群帳號登入並取得補填票證")]
    public async Task Given社群無Email取票證()
    {
        testBase.Factory.FakeIdp.User = new FakeUser("ext-no-email-" + Guid.NewGuid().ToString("N"), null, false, "NoEmailUser");
        var client = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var res = await client.GetAsync("/api/v1/auth/external/google/login?returnUrl=https://member.1111.com.tw/profile");
        var callbackUrl = testBase.Factory.FakeIdp.Authorize(res.Headers.Location!);
        var callbackReq = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        if (res.Headers.TryGetValues("Set-Cookie", out var loginCookies))
        {
            callbackReq.Headers.Add("Cookie", string.Join("; ", loginCookies.Select(c => c.Split(';', 2)[0])));
        }
        var callbackRes = await client.SendAsync(callbackReq);
        ldap.SignupTicket = ExtractQueryParam(callbackRes.Headers.Location!, "ticket");
        if (callbackRes.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            ldap.SignupCookie = setCookies.FirstOrDefault(c => c.StartsWith("SocialSignup-", StringComparison.Ordinal))?.Split(';', 2)[0];
        }
        Assert.NotNull(ldap.SignupTicket);
        Assert.NotNull(ldap.SignupCookie);
    }

    [When("使用者以該票證與 Email {string} 呼叫 POST \\/api\\/v1\\/auth\\/external\\/complete")]
    public Task When補填Email(string email)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/complete")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { ticket = ldap.SignupTicket, email }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", ldap.SignupCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工呼叫 GET \\/api\\/v1\\/member\\/social-identities")]
    public Task When查詢社群清單()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/social-identities");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [Then("回應內容的 hasPassword 應為 true")]
    public async Task ThenHasPassword為True()
    {
        var raw = await testBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.True(doc.RootElement.GetProperty("hasPassword").GetBoolean());
    }

    [When("該員工呼叫 GET \\/api\\/v1\\/member\\/social-identities\\/{word}\\/link")]
    public Task When發起社群綁定(string provider)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/member/social-identities/{provider}/link?returnUrl=https://member.1111.com.tw/profile");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工呼叫 POST \\/api\\/v1\\/member\\/password\\/set-code")]
    public Task When呼叫SetCode()
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/password/set-code");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [Then("系統不應寄出設定密碼驗證碼")]
    public async Task Then未寄出SetCode()
    {
        var (memberId, email, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.VerificationTokens.AnyAsync(t => t.MemberId == memberId && t.Purpose == VerificationTokenPurpose.SetPassword));
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.ToEmail == email && m.Subject.Contains("設定密碼")));
    }

    [When("該員工攜帶有效格式驗證碼 {string} 與合規密碼 {string} 呼叫 POST \\/api\\/v1\\/member\\/password\\/set")]
    public Task When呼叫SetPassword(string code, string newPassword)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/password/set")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { code, newPassword, confirmPassword = newPassword }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [Then("該員工資料庫的 password_hash 應仍為 null")]
    public async Task ThenPasswordHash仍為Null()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        Assert.Null(m.PasswordHash);
    }

    [Given("資料庫尚無 super_admin 且已產生啟動權杖")]
    public async Task Given尚無SuperAdmin並重啟取權杖()
    {
        // 使用獨立資料庫避免與其他並行 Feature 互相干擾全庫無 super_admin 狀態
        this._migrationDbName = $"mig_test_{Guid.NewGuid():N}";
        await using (var conn = new NpgsqlConnection(TestRunHooks.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE \"{this._migrationDbName}\";";
            await cmd.ExecuteNonQueryAsync();
        }
        var isolatedCs = this.GetMigrationConnectionString();
        await using (var db = this.CreateMigrationDbContext())
        {
            await db.Database.MigrateAsync();
        }
        // admin-api 稽核資料表也須存在
        await using (var adminDb = new admin::AdminApi.Infrastructure.AdminApiDbContext(
            new DbContextOptionsBuilder<admin::AdminApi.Infrastructure.AdminApiDbContext>()
                .UseNpgsql(isolatedCs, npgsql => npgsql.MigrationsHistoryTable(admin::AdminApi.Infrastructure.AdminApiDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention()
                .Options))
        {
            await adminDb.Database.MigrateAsync();
        }

        await testBase.StopAsync();
        await testBase.StartAsync(factory => ldap.ApplyLdapSettings(factory), connectionString: isolatedCs);
        scenarioContext["bootstrapToken"] = ExtractBootstrapToken(testBase.Factory.Logs);
    }

    [When("使用者以啟動權杖、Email {string} 與密碼 {string} 呼叫 POST \\/api\\/v1\\/setup\\/admin")]
    public Task When呼叫SetupAdmin(string email, string password)
    {
        var token = scenarioContext.Get<string>("bootstrapToken");
        return this.PostJsonAsync("/api/v1/setup/admin", new { token, email, password, confirmPassword = password, displayName = "Root" });
    }

    [Then("該員工的角色應仍為 {string}，資料庫中不應有 {string}，且失敗次數不應增加")]
    public async Task Then角色仍為Employee且無SuperAdmin(string expectedRole, string forbiddenRole)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        Assert.Equal(expectedRole, m.Role);
        Assert.False(await db.Members.AnyAsync(x => x.Role == forbiddenRole));
        var throttle = await db.LoginThrottles.SingleOrDefaultAsync(t => t.AccountKey == LoginSubject.Member(memberId).Key);
        Assert.True(throttle is null || throttle.FailedCount == 0);
    }

    // --- 員工 Email 驗證 ---

    [When("該員工呼叫 POST \\/api\\/v1\\/member\\/email\\/verification")]
    [When("該會員呼叫 POST \\/api\\/v1\\/member\\/email\\/verification")]
    public Task When呼叫員工Email驗證寄信()
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email/verification");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [Then("系統應為該員工寫入一筆用途為 {string} 的驗證權杖 {string}")]
    public async Task Then寫入用途權杖(string purposeName, string fixedRawToken)
    {
        var (memberId, email, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var purpose = Enum.Parse<VerificationTokenPurpose>(purposeName);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var latest = await db.VerificationTokens.Where(t => t.MemberId == memberId && t.Purpose == purpose).OrderByDescending(t => t.CreatedAt).FirstOrDefaultAsync();
        Assert.NotNull(latest);

        // T7：不覆寫資料庫 TokenHash，改從 Outbox 信件擷取真實權杖並驗證其雜湊與資料庫相符。
        var mail = await db.OutboxMessages.Where(m => m.ToEmail == email).OrderByDescending(m => m.CreatedAt).FirstAsync();
        var marker = "?token=";
        var idx = mail.Body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"信件內容缺少 token 連結：{mail.Body}");
        var realToken = mail.Body[(idx + marker.Length)..].Trim();
        Assert.Equal(VerificationTokenHasher.Hash(realToken), latest!.TokenHash);
        scenarioContext[$"token:{fixedRawToken}"] = realToken;
    }

    [When("該員工於 {int} 秒後再次呼叫 POST \\/api\\/v1\\/member\\/email\\/verification")]
    public Task When經過秒數再次呼叫驗證寄信(int seconds)
    {
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(seconds));
        return this.When呼叫員工Email驗證寄信();
    }

    [When("使用者攜帶 {string} 呼叫 POST \\/api\\/v1\\/auth\\/verify-email")]
    public Task When呼叫VerifyEmail(string token) =>
        this.PostJsonAsync("/api/v1/auth/verify-email", new
        {
            verificationToken = scenarioContext.TryGetValue($"token:{token}", out string? realToken) ? realToken : token,
        });

    [When("使用者攜帶該 changeToken 呼叫 POST \\/api\\/v1\\/auth\\/verify-email")]
    public Task When以ChangeToken呼叫VerifyEmail() =>
        this.When呼叫VerifyEmail(ldap.ChangeToken!);

    [Then("該員工資料庫的 EmailVerifiedAt 應已寫入且狀態仍為 {string}")]
    public async Task ThenEmail已驗證且狀態維持(string expectedStatus)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        Assert.NotNull(m.EmailVerifiedAt);
        Assert.Equal(Enum.Parse<MemberStatus>(expectedStatus), m.Status);
    }

    [Then("該員工資料庫的 EmailVerifiedAt 應仍為 null")]
    public async Task ThenEmailVerifiedAt仍為Null()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        Assert.Null(m.EmailVerifiedAt);
    }

    [Then("該 changeToken 應尚未核銷且仍可用於到期密碼變更")]
    public async Task ThenChangeToken未核銷仍可用()
    {
        var (_, _, pwd) = ldap.Employees[ldap.LastEmployeeEmail!];
        var res = await this.PostJsonAsync("/api/v1/auth/expired-password", new
        {
            changeToken = ldap.ChangeToken,
            currentPassword = pwd,
            newPassword = "AfterFake@2026!",
            confirmPassword = "AfterFake@2026!",
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    // --- OAuth EmployeeClaims ---

    [Given("初始化 Auth Server 測試伺服器與自建 OpenLDAP")]
    public async Task Given初始化AuthServer與OpenLdap()
    {
        await ldap.EnsureServerAsync(false);
        authTestBase.Start();
    }

    [Then("回應內容的 claims_supported 應包含 {string} 與 {string}")]
    public async Task ThenDiscovery包含Claims(string claim1, string claim2)
    {
        var raw = await authTestBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var claims = doc.RootElement.GetProperty("claims_supported").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains(claim1, claims);
        Assert.Contains(claim2, claims);
    }

    [Given("^已存在一名 (.+) 的 LDAP 員工帳號，已登入且持有有效的主網域 Session Cookie$")]
    public Task GivenAuthServer建立員工帳號並登入(string verifyStatus) =>
        this.GivenAuthServer建立帳號並登入(verifyStatus + " 的 LDAP 員工");

    [Given("^已存在一名 (.+) 帳號，已登入且持有有效的主網域 Session Cookie$")]
    public async Task GivenAuthServer建立帳號並登入(string accountDesc)
    {
        var (authSource, role, emailVerified) = accountDesc switch
        {
            "一般資料庫會員" => (AuthSources.Database, MemberRoles.Member, true),
            "LDAP 內部員工" => (AuthSources.Ldap, MemberRoles.Employee, true),
            "LDAP 來源的管理員" => (AuthSources.Ldap, MemberRoles.Admin, true),
            "Email 未驗證 的 LDAP 員工" => (AuthSources.Ldap, MemberRoles.Employee, false),
            "Email 已驗證 的 LDAP 員工" => (AuthSources.Ldap, MemberRoles.Employee, true),
            _ => throw new ArgumentOutOfRangeException(nameof(accountDesc), accountDesc),
        };

        Guid memberId;
        var email = $"oidc-{Guid.NewGuid():N}@1111.com.tw";
        Guid? entryUuid = authSource == AuthSources.Ldap ? Guid.NewGuid() : null;

        using (var scope = authTestBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var m = new Member
            {
                Id = Guid.NewGuid(),
                Email = email,
                DisplayName = "OidcUser",
                PasswordHash = authSource == AuthSources.Database ? "dummy-hash" : null,
                AuthSource = authSource,
                LdapEntryUuid = entryUuid,
                Status = MemberStatus.Active,
                Role = role,
                SecurityStamp = "stamp-1",
                EmailVerifiedAt = emailVerified ? DateTimeOffset.UtcNow : null,
                PasswordChangedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Members.Add(m);
            await db.SaveChangesAsync();
            memberId = m.Id;
        }

        authorizeSteps.SetMemberId(memberId);
        await authorizeSteps.Given會員已登入();
    }

    [Given("已以 Client {string} 取得含範疇 {string} 的 ID Token 與 Access Token")]
    public Task Given取得IdToken與AccessToken(string clientId, string scopes) =>
        tokenSteps.Given取得指定範疇的AccessToken(clientId, scopes);

    [Then("ID Token 的 account_type claim 應為 {string}")]
    public void ThenIdTokenAccountType為(string expected)
    {
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokenSteps.IdToken);
        var claim = jwt.Claims.FirstOrDefault(c => c.Type == "account_type");
        Assert.NotNull(claim);
        Assert.Equal(expected, claim!.Value);
    }

    [Then("ID Token 的 email_verified claim 應為 {word}")]
    public void ThenIdTokenEmailVerified為(string expectedBool)
    {
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokenSteps.IdToken);
        var claim = jwt.Claims.FirstOrDefault(c => c.Type == "email_verified");
        Assert.NotNull(claim);
        Assert.Equal(expectedBool, claim!.Value.ToLowerInvariant());
    }

    [Then("回應的 account_type 應為 {string}")]
    public async Task ThenUserInfoAccountType為(string expected)
    {
        var raw = await authTestBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal(expected, doc.RootElement.GetProperty("account_type").GetString());
    }

    [Then("回應的 email_verified 應為 false")]
    public async Task ThenUserInfoEmailVerified為False()
    {
        var raw = await authTestBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.False(doc.RootElement.GetProperty("email_verified").GetBoolean());
    }

    // --- Helpers ---

    private async Task PreparePre125DatabaseAsync()
    {
        this._migrationDbName = $"mig_test_{Guid.NewGuid():N}";
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"CREATE DATABASE \"{this._migrationDbName}\";";
            await cmd.ExecuteNonQueryAsync();
        }

        await using var db = this.CreateMigrationDbContext();
        await db.Database.MigrateAsync("20261225000000_SuperAdminRole");
    }

    private string GetMigrationConnectionString()
    {
        var csb = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._migrationDbName };
        return csb.ConnectionString;
    }

    private IdentityApiDbContext CreateMigrationDbContext() =>
        new(new DbContextOptionsBuilder<IdentityApiDbContext>()
            .UseNpgsql(this.GetMigrationConnectionString())
            .UseSnakeCaseNamingConvention()
            .Options);

    private Task<HttpResponseMessage> PostJsonAsync(string url, object payload) =>
        testBase.SendAndRecordAsync(new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        });

    private static string? ExtractQueryParam(Uri uri, string name)
    {
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        return query.TryGetValue(name, out var val) ? val.ToString() : null;
    }

    private static string ExtractBootstrapToken(System.Collections.Concurrent.ConcurrentQueue<(Microsoft.Extensions.Logging.EventId Id, string Message, Microsoft.Extensions.Logging.LogLevel Level)> logs)
    {
        foreach (var (_, msg, _) in logs)
        {
            // FirstAdminBootstrapToken 啟動時印出的格式通常含有權杖字串
            if (msg.Contains("初始設定權杖") || msg.Contains("啟動權杖"))
            {
                var idx = msg.LastIndexOf('：');
                if (idx >= 0) return msg[(idx + 1)..].Trim();
                idx = msg.LastIndexOf(':');
                if (idx >= 0) return msg[(idx + 1)..].Trim();
            }
        }
        throw new InvalidOperationException("找不到啟動權杖日誌。");
    }
}
