using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapLoginSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap,
    ScenarioContext scenarioContext)
{
    private const string AuditLogsTable = "audit_logs";
    private string? _isolatedDbName;
    private string? _isolatedConnectionString;
    private int _proxyCountBefore;

    [Given("初始化整合測試伺服器與自建 OpenLDAP")]
    public async Task Given初始化整合測試伺服器與自建OpenLdap()
    {
        var isolated = scenarioContext.ScenarioInfo.Tags.Contains("isolated")
            || scenarioContext.ScenarioInfo.CombinedTags.Contains("isolated");
        var isolatedDb = scenarioContext.ScenarioInfo.Tags.Contains("isolated-db")
            || scenarioContext.ScenarioInfo.CombinedTags.Contains("isolated-db");
        await ldap.EnsureServerAsync(isolated);
        if (isolatedDb)
        {
            this._isolatedDbName = $"ldap_login_{Guid.NewGuid():N}";
            this._isolatedConnectionString = await TestRunHooks.CreateIsolatedDatabaseAsync(this._isolatedDbName);
        }

        await testBase.StartAsync(
            factory =>
            {
                factory.SocialProviders.Add("google");
                factory.SocialProviders.Add("microsoft");
                ldap.ApplyLdapSettings(factory);
            },
            this._isolatedConnectionString);
    }

    [AfterScenario]
    public async Task CleanupAsync()
    {
        try
        {
            if (this._isolatedDbName is not null)
            {
                await testBase.StopAsync();
                await TestRunHooks.DropIsolatedDatabaseAsync(this._isolatedDbName, this._isolatedConnectionString);
            }
        }
        finally
        {
            await ldap.DisposeAsync();
        }
    }

    // --- 建立測試資料 ---

    [Given("已存在一名 Active 的 LDAP 員工 {string}，LDAP 密碼為 {string} 且資料庫鏡像為 null")]
    public Task Given員工鏡像為Null(string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password, setDbMirrorNull: true);

    [Given("已存在一名 Active 的 LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public Task GivenActive員工(string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password);

    [Given("已存在一名 Active 的 LDAP 員工 {string}，LDAP 密碼為 {string}（已確認可 bind）")]
    public async Task GivenActive員工且確認Bind(string email, string password)
    {
        await ldap.CreateEmployeeAsync(testBase, email, password);
        var res = await this.PostJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Given("已存在一名 Active 的 LDAP 員工 {string}，臨時密碼為 {string} 且 pwdReset 為 TRUE")]
    public Task GivenPwdReset員工(string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password, pwdReset: true);

    [Given("已存在一名 Active 且 Email 未驗證的 LDAP 員工 {string}，臨時密碼為 {string} 且 pwdReset 為 TRUE")]
    public Task GivenPwdReset且Email未驗證員工(string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: false, pwdReset: true);

    [Given("已存在一名 Active 的 LDAP 員工 {string}，LDAP 密碼為 {string} 且回填 pwdChangedTime 為 {int} 天前")]
    public Task Given員工回填天數(string email, string password, int days) =>
        ldap.CreateEmployeeAsync(testBase, email, password, backdateDays: days);

    [Given("已存在一名 Active 的 LDAP 員工 {string}，LDAP 密碼為 {string}（已確認可 bind）且回填 pwdChangedTime 為 {int} 天前")]
    public async Task Given員工確認Bind後回填天數(string email, string password, int days)
    {
        var (memberId, _) = await ldap.CreateEmployeeAsync(testBase, email, password);
        var res = await this.PostJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var dn = $"uid={memberId:D},{LdapServer.People}";
        var targetTime = DateTimeOffset.UtcNow.AddDays(-days).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdChangedTime\npwdChangedTime: {targetTime}\n");
    }

    [Given("已存在一名 Active 且 Email 未驗證的 LDAP 員工 {string}，LDAP 密碼為 {string} 且回填 pwdChangedTime 為 {int} 天前（pwdReset 非 TRUE）")]
    public Task Given員工未驗證且回填(string email, string password, int days) =>
        ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: false, pwdReset: false, backdateDays: days);

    [Given("已存在一名 Active 且 Email 未驗證的 LDAP 員工 {string}，資料庫鏡像 password_changed_at 為 {int} 天前")]
    public async Task Given員工鏡像天數(string email, int days)
    {
        var (memberId, _) = await ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", emailVerified: false);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-days);
        await db.SaveChangesAsync();
    }

    [Given("已存在一名 {word} 的 LDAP 員工 {string}，資料庫鏡像 password_changed_at 為 {int} 天前")]
    public async Task Given狀態員工鏡像天數(string statusStr, string email, int days)
    {
        var status = Enum.Parse<MemberStatus>(statusStr);
        var (memberId, _) = await ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!", status: status);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-days);
        await db.SaveChangesAsync();
    }

    [Given("已存在一名 Active 的一般資料庫會員 {string}，密碼為 {string}")]
    public async Task Given一般資料庫會員(string email, string password)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var old = await db.Members.Where(x => x.Email.ToLower() == email.ToLower()).ToListAsync();
        if (old.Count > 0)
        {
            db.Members.RemoveRange(old);
            await db.SaveChangesAsync();
        }
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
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
        m.PasswordHash = hasher.HashPassword(m, password);
        db.Members.Add(m);
        await db.SaveChangesAsync();
    }

    [Given("已存在一名 Active 的 LDAP 員工 {string}")]
    public Task GivenActive員工預設密碼(string email) =>
        ldap.CreateEmployeeAsync(testBase, email, "Ld@pPass2026!");

    [Given("已存在一名角色為 {string} 的 LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public Task Given角色員工(string role, string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: true, role: role);

    // --- 狀態操作 ---

    [Given("該會員已累計連續登入失敗 {int} 次")]
    public async Task Given累計失敗(int count)
    {
        var email = ldap.LastEmployeeEmail!;
        var (memberId, _, _) = ldap.Employees[email];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var key = LoginSubject.Member(memberId).Key;
        db.LoginThrottles.Add(new LoginThrottle { AccountKey = key, FailedCount = count, LastFailureAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }

    [Given("該員工在平台外更新了 LDAP 密碼為 {string} 使 pwdChangedTime 比資料庫鏡像新")]
    public async Task Given平台外更新密碼(string newPassword)
    {
        var email = ldap.LastEmployeeEmail!;
        var (memberId, _, oldPassword) = ldap.Employees[email];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        // 把資料庫鏡像設成 1 天前，並以本人身分在平台外更新密碼（不觸發 pwdReset: TRUE）
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var member = await db.Members.SingleAsync(m => m.Id == memberId);
            member.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }
        using var conn = LdapProbe.Ldap.Connect("127.0.0.1", ldap.Server.Port, ldap.Server.CaDirectory);
        LdapProbe.Ldap.Bind(conn, dn, oldPassword);
        LdapProbe.Ldap.ChangePassword(conn, oldPassword, newPassword);
    }

    [Given("該員工已啟用 Authenticator 第二因子")]
    public async Task Given員工啟用Authenticator()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var now = testBase.TimeProvider.GetUtcNow();
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = memberId,
            ProtectedSecret = protector.Protect("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP"),
            EnabledAt = now,
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
    }

    [Given("該員工已登入並持有 Session Cookie 且已綁定 {string} 社群身分")]
    public async Task Given員工已登入且綁定社群(string provider)
    {
        var (memberId, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            Provider = provider,
            Subject = "sub-" + Guid.NewGuid().ToString("N"),
            LinkedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    [Given("該員工已登入並持有 Session Cookie")]
    public async Task Given員工已登入()
    {
        var (memberId, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
        _ = memberId;
    }

    [Given("該員工已登入並持有 Session Cookie，另有另一台裝置的有效 Session")]
    [Given("該員工已登入並持有 Session Cookie，且另有另一台裝置的有效 Session")]
    public async Task Given員工已登入且另有Session()
    {
        var (_, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        ldap.OtherSessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
    }

    [Given("該會員另有一個有效的舊 Session 與授權之第三方 Token")]
    [Given("該員工已有一個有效的舊 Session 與授權之第三方 Token")]
    public async Task Given另有舊Session與第三方Token()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var oldSessionId = Guid.NewGuid();
        db.Sessions.Add(new Session
        {
            Id = oldSessionId,
            MemberId = memberId,
            AuthMethod = SessionAuthMethods.Password,
            CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-1),
        });
        await db.SaveChangesAsync();

        // T2：透過 IOpenIddictTokenManager 建立真實的 Valid Token，確保撤銷時確實呼叫 RevokeAllTokensAsync。
        var tokenManager = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>();
        var createdToken = await tokenManager.CreateAsync(new OpenIddict.Abstractions.OpenIddictTokenDescriptor
        {
            Subject = memberId.ToString(),
            Status = OpenIddict.Abstractions.OpenIddictConstants.Statuses.Valid,
            Type = "refresh_token",
            ReferenceId = "ref-" + Guid.NewGuid().ToString("N"),
            CreationDate = DateTimeOffset.UtcNow.AddHours(-1),
            ExpirationDate = DateTimeOffset.UtcNow.AddDays(30),
        });
        var tokenId = await tokenManager.GetIdAsync(createdToken);
        scenarioContext["oldSessionId"] = oldSessionId;
        scenarioContext["oldTokenId"] = tokenId!;
    }

    [Given("該員工已有一個登入中的 Session")]
    public async Task Given已有登入中Session()
    {
        var (_, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
    }

    [Given("該員工已有一個登入中的 Session 與有效的 changeToken")]
    public async Task Given已有Session與ChangeToken()
    {
        var (memberId, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        ldap.SessionCookie = await ldap.LoginAndGetCookieAsync(testBase, email, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var expiredHandler = scope.ServiceProvider.GetRequiredService<ExpiredPasswordHandler>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        ldap.ChangeToken = await expiredHandler.IssueAsync(member, null, CancellationToken.None);
    }

    [Given("該會員以臨時密碼登入並取得 changeToken")]
    [Given("該員工以臨時密碼登入並取得 changeToken")]
    public async Task Given臨時密碼登入取ChangeToken()
    {
        var (_, email, password) = ldap.Employees[ldap.LastEmployeeEmail!];
        var res = await this.PostJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        ldap.ChangeToken = await this.ExtractJsonPropertyAsync(res, "changeToken");
        Assert.NotNull(ldap.ChangeToken);
    }

    [Given("將 {string} 設為資料庫 Suspended 且 LDAP 已設定 pwdEndTime")]
    public async Task Given設為Suspended且Ldap停用(string email)
    {
        var (memberId, _, _) = ldap.Employees[email];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var endTime = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: {endTime}\n");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.Status = MemberStatus.Suspended;
        await db.SaveChangesAsync();
    }

    [Given("僅將 {string} 的資料庫設為 Suspended（LDAP 尚未設定 pwdEndTime）")]
    public async Task Given僅資料庫設為Suspended(string email)
    {
        var (memberId, _, _) = ldap.Employees[email];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.Status = MemberStatus.Suspended;
        await db.SaveChangesAsync();
    }

    [Given("該員工資料庫鏡像的 password_changed_at 已超過 180 天")]
    public async Task Given鏡像已超過180天()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.PasswordChangedAt = DateTimeOffset.UtcNow.AddDays(-181);
        await db.SaveChangesAsync();
    }

    [Given("將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID")]
    public async Task Given修改資料庫EntryUuid()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        member.LdapEntryUuid = Guid.NewGuid();
        await db.SaveChangesAsync();
    }

    [Given("該員工已有登入失敗停用與舊 Session")]
    public async Task Given已有停用與舊Session()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var oldSessionId = Guid.NewGuid();
        db.Sessions.Add(new Session
        {
            Id = oldSessionId,
            MemberId = memberId,
            AuthMethod = SessionAuthMethods.Password,
            CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-1),
        });
        db.LoginThrottles.Add(new LoginThrottle
        {
            AccountKey = LoginSubject.Member(memberId).Key,
            FailedCount = 100,
            DisabledAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            LastFailureAt = DateTimeOffset.UtcNow.AddMinutes(-10),
        });
        await db.SaveChangesAsync();
        scenarioContext["oldSessionId"] = oldSessionId;
    }

    [Given("該員工已透過忘記密碼取得重設權杖 {string}")]
    public async Task Given員工取得重設權杖(string token)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TokenHash = VerificationTokenHasher.Hash(token),
            Purpose = VerificationTokenPurpose.PasswordReset,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        ldap.ResetToken = token;
    }

    // --- 操作 ---

    [When("使用者以 Email {string} 錯誤密碼連續呼叫登入 API {int} 次")]
    public async Task When錯誤密碼連續登入(string email, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await this.PostJsonAsync("/api/v1/auth/login", new { email, password = "Wrong@Password2026!" });
        }
    }

    [When("在等待期間以正確密碼 {string} 呼叫登入 API")]
    public Task When等待期間正確密碼登入(string password) =>
        this.PostJsonAsync("/api/v1/auth/login", new { email = ldap.LastEmployeeEmail!, password });

    [When("使用者以 Email {string} 錯誤密碼呼叫登入 API")]
    public Task When錯誤密碼呼叫登入(string email) =>
        this.PostJsonAsync("/api/v1/auth/login", new { email, password = "Wrong@Password2026!" });

    [When("使用者以 Email {string} 正確密碼 {string} 呼叫登入 API")]
    [When("使用者以員工 Email {string} 密碼 {string} 呼叫登入 API")]
    [When("使用者以資料庫會員 Email {string} 密碼 {string} 呼叫登入 API")]
    [When("使用者以未註冊 Email {string} 密碼 {string} 呼叫登入 API")]
    public async Task When指定帳密登入(string email, string password)
    {
        var res = await this.PostJsonAsync("/api/v1/auth/login", new { email, password });
        if ((int)res.StatusCode == 202)
        {
            var body = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("challengeToken", out var ct))
            {
                ldap.ChallengeToken = ct.GetString();
            }
        }
    }

    [When("使用者以 challengeToken 與正確 TOTP 驗證碼完成二階段登入")]
    public async Task When完成二階段登入()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var cred = await db.TwoFactorCredentials.SingleAsync(c => c.MemberId == memberId);
        // 透過 TwoFactorHandler 解密取得測試 TOTP 驗證碼
        var protector = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()
            .CreateProtector(TwoFactorHandler.SecretPurpose);
        var secret = protector.Unprotect(cred.ProtectedSecret);
        var code = TotpTestHelper.CodeAt(secret, testBase.TimeProvider.GetUtcNow());

        var res = await this.PostJsonAsync("/api/v1/auth/login/two-factor", new { challengeToken = ldap.ChallengeToken, code });
        if ((int)res.StatusCode == 403)
        {
            ldap.ChangeToken = await this.ExtractJsonPropertyAsync(res, "changeToken");
        }
    }

    [When("以 changeToken、currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更 API")]
    [When("以 changeToken、currentPassword {string} 與強度不足的新密碼 {string} 呼叫到期密碼變更 API")]
    [When("以 changeToken、currentPassword {string} 與臨時密碼相同的 {string} 呼叫到期密碼變更 API")]
    [When("以 changeToken、currentPassword {string} 與合規新密碼 {string} 呼叫到期密碼變更 API")]
    [When("以 changeToken、錯誤的 currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更 API")]
    [When("以同一 changeToken、正確的 currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更 API")]
    [When("使用者以該員工的 changeToken、currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更 API")]
    public Task When到期密碼變更(string currentPassword, string newPassword) =>
        this.PostJsonAsync("/api/v1/auth/expired-password", new
        {
            changeToken = ldap.ChangeToken,
            currentPassword,
            newPassword,
            confirmPassword = newPassword,
        });

    [When("不帶 currentPassword 呼叫到期密碼變更 API")]
    public Task When不帶CurrentPassword到期變更() =>
        this.PostJsonAsync("/api/v1/auth/expired-password", new
        {
            changeToken = ldap.ChangeToken,
            newPassword = "NewLd@p2026!",
            confirmPassword = "NewLd@p2026!",
        });

    [When("以同一 changeToken 與 currentPassword {string} 同時送出 {int} 次不同的合規新密碼")]
    public async Task When並行到期密碼變更(string currentPassword, int count)
    {
        ldap.ParallelStatuses.Clear();
        ldap.ParallelErrorTypes.Clear();
        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            var newPassword = $"RaceLd@p{i}2026!";
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/expired-password")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { changeToken = ldap.ChangeToken, currentPassword, newPassword, confirmPassword = newPassword }),
                    Encoding.UTF8,
                    "application/json"),
            };
            var res = await testBase.Client.SendAsync(req);
            string? errType = null;
            if (!res.IsSuccessStatusCode)
            {
                var raw = await res.Content.ReadAsStringAsync();
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("type", out var t)) errType = t.GetString();
                }
                catch { }
            }
            return ((int)res.StatusCode, errType, newPassword);
        });
        var results = await Task.WhenAll(tasks);
        foreach (var (status, errType, pwd) in results)
        {
            ldap.ParallelStatuses.Add(status);
            ldap.ParallelErrorTypes.Add(errType);
            if (status == 200)
            {
                scenarioContext["raceWinnerPassword"] = pwd;
            }
        }
    }

    [When("該員工呼叫 PUT \\/api\\/v1\\/member\\/password，目前密碼為 {string}、新密碼為 {string}")]
    public Task When主動改密碼(string currentPassword, string newPassword)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/password")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { currentPassword, newPassword, confirmPassword = newPassword }),
                Encoding.UTF8,
                "application/json"),
        };
        if (ldap.SessionCookie is not null)
        {
            req.Headers.Add("Cookie", ldap.SessionCookie);
        }
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工不帶密碼呼叫 DELETE \\/api\\/v1\\/member\\/social-identities\\/{word}")]
    public Task When不帶密碼解除社群綁定(string provider)
    {
        this._proxyCountBefore = ldap.Proxy?.ConnectionCount ?? 0;
        var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/social-identities/{provider}")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工以既有的 Session Cookie 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When以Session查個人資料()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工呼叫 GET \\/api\\/v1\\/member\\/password\\/status")]
    public Task When查詢密碼狀態()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/password/status");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        return testBase.SendAndRecordAsync(req);
    }

    [When("該員工呼叫 GET \\/connect\\/authorize")]
    public async Task When呼叫Authorize()
    {
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
            if (await manager.FindByClientIdAsync("member-web-spa") is null)
            {
                await manager.CreateAsync(new OpenIddict.Abstractions.OpenIddictApplicationDescriptor
                {
                    ClientId = "member-web-spa",
                    ClientType = OpenIddict.Abstractions.OpenIddictConstants.ClientTypes.Public,
                    RedirectUris = { new Uri("https://member.1111.com.tw/oauth/callback") },
                    Permissions =
                    {
                        OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Authorization,
                        OpenIddict.Abstractions.OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                        OpenIddict.Abstractions.OpenIddictConstants.Permissions.ResponseTypes.Code,
                        OpenIddict.Abstractions.OpenIddictConstants.Permissions.Scopes.Profile,
                    },
                });
            }
        }

        using var noRedirectClient = testBase.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        var req = new HttpRequestMessage(HttpMethod.Get, "/connect/authorize?client_id=member-web-spa&redirect_uri=https%3A%2F%2Fmember.1111.com.tw%2Foauth%2Fcallback&response_type=code&scope=openid&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256");
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        await testBase.SendAndRecordAsync(req, noRedirectClient);
    }

    // --- 故障與寫入順序模擬 ---

    [When("OpenLDAP 服務停止（無法連線）")]
    public Task When停止OpenLdap() => ldap.Server.StopAsync();

    [When("OpenLDAP 服務恢復正常")]
    public async Task When恢復OpenLdap()
    {
        await Cli.RunAsync("docker", ["start", ldap.Server.Id]);
        for (var i = 0; i < 30; i++)
        {
            try
            {
                await ldap.Server.ExecAsync("ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-b", LdapServer.Base, "-s", "base");
                return;
            }
            catch
            {
                await Task.Delay(200);
            }
        }
    }

    [When("OpenLDAP 發生 {string}")]
    public async Task WhenOpenLdap發生故障(string fault)
    {
        switch (fault)
        {
            case "服務停止（無法連線）":
                await ldap.Server.StopAsync();
                break;
            case "服務帳號密碼錯誤":
                await File.WriteAllTextAsync(ldap.ServicePasswordFile, "wrong-service-password");
                break;
            case "服務帳號密碼檔不存在":
                File.Delete(ldap.ServicePasswordFile);
                break;
            case "未設定 Ldap__Url":
                testBase.Factory.Services.GetRequiredService<IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue.Url = null;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault);
        }
    }

    [When("稽核紀錄資料表無法寫入時，該員工呼叫 PUT \\/api\\/v1\\/member\\/password")]
    public async Task When稽核表異常改密碼()
    {
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {AuditLogsTable} RENAME TO {AuditLogsTable}_bak;");
        }

        try
        {
            var (_, _, pwd) = ldap.Employees[ldap.LastEmployeeEmail!];
            await this.When主動改密碼(pwd, "FailAudit@2026!");
        }
        finally
        {
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {AuditLogsTable}_bak RENAME TO {AuditLogsTable};");
        }
    }

    [When("稽核表正常但 OpenLDAP 設為 olcReadOnly=TRUE（bind 成功但寫入失敗）時，該員工呼叫 PUT \\/api\\/v1\\/member\\/password")]
    public async Task WhenLdap唯讀改密碼()
    {
        var (memberId, _, pwd) = ldap.Employees[ldap.LastEmployeeEmail!];
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var m = await db.Members.SingleAsync(x => x.Id == memberId);
            scenarioContext["snapshotStamp"] = m.SecurityStamp;
            scenarioContext["snapshotChangedAt"] = m.PasswordChangedAt;
        }

        await ldap.Server.AdminModifyAsync("dn: olcDatabase={1}mdb,cn=config\nchangetype: modify\nreplace: olcReadOnly\nolcReadOnly: TRUE\n");
        await this.When主動改密碼(pwd, "ReadOnly@2026!");
    }

    // --- 忘記密碼與自助重設 ---

    [When("分別以 {string} 與未註冊的 {string} 呼叫忘記密碼 API")]
    public async Task When分別呼叫忘記密碼(string emailA, string emailB)
    {
        var r1 = await this.PostJsonAsync("/api/v1/auth/forgot-password", new { email = emailA });
        var b1 = await r1.Content.ReadAsStringAsync();
        var r2 = await this.PostJsonAsync("/api/v1/auth/forgot-password", new { email = emailB });
        var b2 = await r2.Content.ReadAsStringAsync();
        scenarioContext["forgotA"] = ((int)r1.StatusCode, b1);
        scenarioContext["forgotB"] = ((int)r2.StatusCode, b2);
    }

    [When("使用者攜帶 {string} 與新密碼 {string} 呼叫重設密碼 API")]
    [When("使用者再次攜帶 {string} 與新密碼 {string} 呼叫重設密碼 API")]
    [When("使用者攜帶 {string} 與舊密碼 {string} 呼叫重設密碼 API")]
    public Task When呼叫重設密碼(string token, string newPassword) =>
        this.PostJsonAsync("/api/v1/auth/reset-password", new { verificationToken = token, newPassword, confirmPassword = newPassword });

    [When("執行變更：{string}")]
    public async Task When執行自助重設衝突變更(string condition)
    {
        var email = ldap.LastEmployeeEmail!;
        var (memberId, _, _) = ldap.Employees[email];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        switch (condition)
        {
            case "管理員已重設使 pwdReset 為 TRUE":
                await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: userPassword\nuserPassword: AdminReset@2026!\n-\nreplace: pwdReset\npwdReset: TRUE\n");
                ldap.Employees[email] = (memberId, email, "AdminReset@2026!");
                break;
            case "該員工已於平台外改過密碼而未到期":
                await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: userPassword\nuserPassword: SelfChanged@2026!\n");
                // 刪除管理員設密觸發的 pwdReset，確保該帳號處於「非 pwdReset 且未到期」狀態（T3）。
                await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\ndelete: pwdReset\n");
                ldap.Employees[email] = (memberId, email, "SelfChanged@2026!");
                scenarioContext["expectedUnchangedPassword"] = "SelfChanged@2026!";
                break;
            case "LDAP 已寫入 pwdEndTime":
                var endTime = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
                await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: {endTime}\n");
                break;
            case "資料庫狀態改為 Suspended":
                using (var scope = testBase.Factory.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                    var m = await db.Members.SingleAsync(x => x.Id == memberId);
                    m.Status = MemberStatus.Suspended;
                    await db.SaveChangesAsync();
                }
                break;
            case "資料庫 ldap_entry_uuid 不符":
                using (var scope = testBase.Factory.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
                    var m = await db.Members.SingleAsync(x => x.Id == memberId);
                    m.LdapEntryUuid = Guid.NewGuid();
                    await db.SaveChangesAsync();
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(condition), condition);
        }
    }

    // --- A6 / A7 獨立行程與掛起代理 ---

    [Given("在未載入 LdapProbe 的獨立行程啟動 identity-api 並連接自建 OpenLDAP")]
    public void Given準備獨立行程()
    {
        // A6：使用獨立子行程執行未參考 LdapProbe 的測試驗證（將在 When 步驟啟動）
        scenarioContext["isolatedProcessReady"] = true;
    }

    [Given("已存在 {int} 名 Active 的 LDAP 員工，LDAP 密碼皆為 {string}")]
    public async Task Given建立多名員工(int count, string password)
    {
        var emails = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var email = $"bulk-{i}-{Guid.NewGuid():N}@1111.com.tw";
            await ldap.CreateEmployeeAsync(testBase, email, password);
            emails.Add(email);
        }
        scenarioContext["bulkEmails"] = (emails, password);
    }

    [When("任一名員工完成一次登入")]
    public async Task When獨立行程登入一次並檢查Option()
    {
        var (emails, password) = ((List<string> Emails, string Password))scenarioContext["bulkEmails"];
        var (memberId, _, _) = ldap.Employees[emails[0]];
        // T4（A6）：在完全獨立的 OS 子行程（只載入 IdentityApi.dll，未載入 LdapProbe.dll）實際透過 OpenLdapDirectoryService 完成一次 LDAP 登入，再以 ldap_get_option 讀取該行程內全域值
        var tempDir = Directory.CreateTempSubdirectory("restart-probe-");
        try
        {
            var identityDll = typeof(IdentityApi.Directories.OpenLdapDirectoryService).Assembly.Location;
            var protocolsDll = Path.Combine(AppContext.BaseDirectory, "runtimes", "linux", "lib", "net10.0", "System.DirectoryServices.Protocols.dll");
            var csproj = """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="IdentityApi"><HintPath>IDENTITY_DLL</HintPath></Reference>
                    <Reference Include="System.DirectoryServices.Protocols"><HintPath>PROTOCOLS_DLL</HintPath></Reference>
                  </ItemGroup>
                </Project>
                """
                .Replace("IDENTITY_DLL", identityDll)
                .Replace("PROTOCOLS_DLL", protocolsDll);
            await File.WriteAllTextAsync(Path.Combine(tempDir.FullName, "Probe.csproj"), csproj);
            var programCs = $$"""
                using System.Runtime.InteropServices;
                using IdentityApi.Directories;
                using IdentityApi.Entities;
                using Microsoft.Extensions.Logging.Abstractions;
                using Microsoft.Extensions.Options;

                [DllImport("libldap.so.2")]
                static extern int ldap_get_option(IntPtr ld, int option, out int value);

                var opts = new TestOptionsMonitor(new LdapOptions
                {
                    Url = "ldaps://127.0.0.1:{{ldap.Server.Port}}",
                    BaseDn = "{{LdapServer.Base}}",
                    ServiceDn = "{{LdapServer.ServiceDn}}",
                    ServicePasswordFile = "{{ldap.ServicePasswordFile.Replace("\\", "\\\\")}}",
                    TrustedCertificatesDirectory = "{{ldap.Server.CaDirectory.Replace("\\", "\\\\")}}",
                    TimeoutSeconds = 3,
                });
                var service = new OpenLdapDirectoryService(opts, NullLogger<OpenLdapDirectoryService>.Instance);
                var member = new Member { Id = Guid.Parse("{{memberId:D}}"), Email = "{{emails[0]}}", DisplayName = "Probe", SecurityStamp = "probe", LdapEntryUuid = Guid.Parse("{{(await ldap.Server.AdminReadAsync($"uid={memberId:D},{LdapServer.People}", "entryUUID")).Single()}}") };
                var res = await service.VerifyUserAsync(member, "{{password}}", CancellationToken.None);
                if (!res.Succeeded) throw new InvalidOperationException("Isolated process LDAP login failed.");
                ldap_get_option(IntPtr.Zero, 0x0009, out var val);
                Console.WriteLine($"LDAP_OPT_RESTART={val}");

                sealed class TestOptionsMonitor(LdapOptions current) : IOptionsMonitor<LdapOptions>
                {
                    public LdapOptions CurrentValue => current;
                    public LdapOptions Get(string? name) => current;
                    public IDisposable? OnChange(Action<LdapOptions, string?> listener) => null;
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(tempDir.FullName, "Program.cs"), programCs);
            var output = await Cli.RunAsync("dotnet", ["run", "--project", tempDir.FullName, "-v", "q"]);
            scenarioContext["restartOutput"] = output;
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }

        // 並於受測伺服器完成一次登入
        await this.When指定帳密登入(emails[0], password);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Then("該行程內 libldap 的全域選項 LDAP_OPT_RESTART 應為 on")]
    public void Then獨立行程Restart為On()
    {
        var output = scenarioContext.Get<string>("restartOutput");
        // OpenLDAP libldap 的 LDAP_OPT_ON 在 ldap_get_option 回傳 -1（all bits 1）或 1
        Assert.True(output.Contains("LDAP_OPT_RESTART=-1") || output.Contains("LDAP_OPT_RESTART=1"), $"Actual: {output}");
    }

    [When("在產生子行程訊號的環境下以分散來源 IP 同時送出 {int} 次員工登入請求")]
    public async Task When分散Ip同時送出登入(int count)
    {
        var (emails, password) = ((List<string> Emails, string Password))scenarioContext["bulkEmails"];
        using var sigCts = new CancellationTokenSource();
        var signalTask = Task.Run(async () =>
        {
            while (!sigCts.IsCancellationRequested)
            {
                using var p = Process.Start(new ProcessStartInfo("true") { CreateNoWindow = true });
                if (p is not null) await p.WaitForExitAsync(sigCts.Token);
            }
        });

        var statuses = await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
        {
            var email = emails[i % emails.Count];
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { email, password }), Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Forwarded-For", $"198.51.100.{10 + (i % 200)}");
            var res = await testBase.Client.SendAsync(req);
            return (int)res.StatusCode;
        }));
        await sigCts.CancelAsync();
        try { await signalTask; } catch { }
        ldap.ParallelStatuses.Clear();
        ldap.ParallelStatuses.AddRange(statuses);
    }

    [Then("所有 {int} 次請求皆應回傳 200")]
    public void Then全部請求皆回傳200(int count)
    {
        Assert.Equal(count, ldap.ParallelStatuses.Count);
        Assert.All(ldap.ParallelStatuses, s => Assert.Equal(200, s));
    }

    [Given("測試行程未設定 LDAPNETWORK_TIMEOUT，且經由會在 TLS 與 bind 完成後停止轉送的 TCP 代理連接 OpenLDAP")]
    public async Task Given經由掛起代理連接OpenLdap()
    {
        Assert.Null(Environment.GetEnvironmentVariable("LDAPNETWORK_TIMEOUT"));
        ldap.Proxy = new HangingTcpProxy(ldap.Server.Port);
        ldap.Proxy.Start(hangSecondAfterBind: true);
        await testBase.StopAsync();
        await testBase.StartAsync(factory =>
        {
            ldap.ApplyLdapSettings(factory, overrideUrl: $"ldaps://127.0.0.1:{ldap.Proxy.Port}");
            factory.Settings["Ldap:TimeoutSeconds"] = "2";
        });
    }

    [Given("測試行程未設定 LDAPTIMEOUT，且經由收到 BindRequest 後永不回應的 TCP 代理連接 OpenLDAP")]
    public async Task Given經由不回應Bind的代理連接OpenLdap()
    {
        Assert.Null(Environment.GetEnvironmentVariable("LDAPTIMEOUT"));
        ldap.Proxy = new HangingTcpProxy(ldap.Server.Port);
        ldap.Proxy.StartBlackHoleAtBind();
        await testBase.StopAsync();
        await testBase.StartAsync(factory =>
        {
            ldap.ApplyLdapSettings(factory, overrideUrl: $"ldaps://127.0.0.1:{ldap.Proxy.Port}");
            factory.Settings["Ldap:TimeoutSeconds"] = "2";
        });
    }

    [Then("代理應停在第一條連線的 bind")]
    public void Then代理停在第一條連線的Bind()
    {
        Assert.True(ldap.Proxy!.HasHung);
        Assert.Equal(1, ldap.Proxy.ConnectionCount);
    }

    [When("等待 {int} 秒後 TCP 代理恢復轉送新連線")]
    public async Task When等待後代理恢復(int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        ldap.Proxy!.Resume();
    }

    [When("TCP 代理恢復正常轉送並再次以 Email {string} 密碼 {string} 呼叫登入 API")]
    public async Task When代理恢復正常再次登入(string email, string password)
    {
        ldap.Proxy!.Resume();
        await this.When指定帳密登入(email, password);
    }

    [Then("應用程式應在設定期限內返回")]
    public void Then在設定期限內返回()
    {
        Assert.True(ldap.Proxy!.HasHung);
        Assert.InRange(testBase.LastElapsed, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(5));
    }

    [Then("先前逾時的 LDAP 連線應已完成關閉")]
    public async Task Then逾時連線已關閉()
    {
        var closed = await ldap.Proxy!.WaitUntilActiveConnectionsClosedAsync(TimeSpan.FromSeconds(5));
        Assert.True(closed);
    }

    // --- 斷言 ---

    [Then("回應的 passwordExpiresAt 應為 LDAP 設定時間加 180 天")]
    public async Task ThenPasswordExpiresAt為Ldap設定加180天()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var rawTime = (await ldap.Server.AdminReadAsync(dn, "pwdChangedTime")).Single();
        var ldapTime = DateTimeOffset.ParseExact(rawTime, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        var expected = ldapTime + IdentityApi.Domain.PasswordPolicy.MaxAge;

        var raw = await testBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var actual = doc.RootElement.GetProperty("passwordExpiresAt").GetDateTimeOffset();
        Assert.True(Math.Abs((actual - expected).TotalSeconds) <= 2);
    }

    [Then("第 {int} 次回應狀態碼應為 {int} 且包含 Retry-After 標頭")]
    public void Then第次回應含RetryAfter(int times, int expectedStatus)
    {
        _ = times;
        Assert.NotNull(testBase.LastResponse);
        Assert.Equal(expectedStatus, (int)testBase.LastResponse!.StatusCode);
        Assert.True(testBase.LastResponse.Headers.Contains("Retry-After"));
    }

    [Then("系統應為該員工寫入一筆尚未使用的重設密碼驗證權杖")]
    public async Task Then應寫入重設權杖()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.VerificationTokens.AnyAsync(t => t.MemberId == memberId && t.Purpose == VerificationTokenPurpose.PasswordReset && t.UsedAt == null));
    }

    [Then("該會員資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime")]
    [Then("該員工資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime")]
    public async Task Then資料庫鏡像已同步()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var raw = (await ldap.Server.AdminReadAsync(dn, "pwdChangedTime")).Single();
        var ldapTime = DateTimeOffset.ParseExact(raw, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        Assert.NotNull(member.PasswordChangedAt);
        Assert.True(Math.Abs((member.PasswordChangedAt!.Value - ldapTime).TotalSeconds) <= 2);
    }

    [Then("舊 Session 與第三方 Token 應已失效")]
    public async Task Then舊Session已失效()
    {
        var oldSessionId = scenarioContext.Get<Guid>("oldSessionId");
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = await db.Sessions.SingleAsync(s => s.Id == oldSessionId);
        Assert.NotNull(session.RevokedAt);
        if (scenarioContext.TryGetValue("oldTokenId", out string? oldTokenId))
        {
            var tokenManager = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>();
            var token = await tokenManager.FindByIdAsync(oldTokenId!);
            Assert.NotNull(token);
            Assert.Equal(OpenIddict.Abstractions.OpenIddictConstants.Statuses.Revoked, await tokenManager.GetStatusAsync(token!));
        }
    }

    [Then("系統應寫入 action 為 {string} 的稽核紀錄")]
    [Then("系統應寫入且提交 action 為 {string} 的稽核紀錄")]
    public async Task Then應有稽核紀錄(string action)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {AuditLogsTable} WHERE target_id = @id AND action = @action";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "id"; p1.Value = memberId.ToString(); cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "action"; p2.Value = action; cmd.Parameters.Add(p2);
        var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        Assert.True(count >= 1);
    }

    [Then("該員工應有 1 筆 action 為 {string} 且 details.authSource 為 {string} 的稽核紀錄")]
    public async Task Then應有含AuthSource的稽核紀錄(string action, string authSource)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {AuditLogsTable} WHERE target_id = @id AND action = @action AND details_json->>'authSource' = @src";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "id"; p1.Value = memberId.ToString(); cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "action"; p2.Value = action; cmd.Parameters.Add(p2);
        var p3 = cmd.CreateParameter(); p3.ParameterName = "src"; p3.Value = authSource; cmd.Parameters.Add(p3);
        var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        Assert.True(count >= 1);
    }

    [Then("系統寄給 {string} 的停用通知信應包含「請洽管理員」且不應包含「忘記密碼」")]
    public async Task Then停用通知信寫請洽管理員(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var mail = await db.OutboxMessages.Where(m => m.ToEmail == email).OrderByDescending(m => m.CreatedAt).FirstAsync();
        Assert.Contains("請洽管理員", mail.Body);
        Assert.DoesNotContain("忘記密碼", mail.Body);
    }

    [Then("系統不應對 OpenLDAP 發送 unauthenticated bind")]
    public void Then不應發送匿名Bind()
    {
        // T1：透過掛載的連線計數代理驗證空白密碼未建立任何連往 OpenLDAP 的連線。
        Assert.NotNull(ldap.Proxy);
        Assert.Equal(this._proxyCountBefore, ldap.Proxy!.ConnectionCount);
    }

    [Then("回應應帶有 challengeToken 且不發給 Session Cookie")]
    public async Task Then帶有ChallengeToken無Cookie()
    {
        ldap.ChallengeToken = await this.ExtractJsonPropertyAsync(testBase.LastResponse!, "challengeToken");
        Assert.NotNull(ldap.ChallengeToken);
        Assert.Null(LdapTestContext.ExtractSessionCookie(testBase.LastResponse!));
    }

    [Then("回應應帶有 changeToken 與 details.trigger 為 {string}")]
    public async Task Then帶有ChangeToken與Trigger(string trigger)
    {
        var raw = await testBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.True(doc.RootElement.TryGetProperty("changeToken", out var ct));
        Assert.False(string.IsNullOrEmpty(ct.GetString()));
        Assert.True(doc.RootElement.TryGetProperty("details", out var details));
        Assert.Equal(trigger, details.GetProperty("trigger").GetString());
    }

    private async Task<string?> ExtractJsonPropertyAsync(HttpResponseMessage response, string propertyName)
    {
        var raw = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.TryGetProperty(propertyName, out var prop) ? prop.GetString() : null;
    }

    [Then("LDAP 中該員工的 pwdReset 應已清除")]
    [Then("LDAP 中該員工的 pwdReset 應非 TRUE")]
    public async Task ThenPwdReset已清除()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var values = await ldap.Server.AdminReadAsync(dn, "pwdReset");
        Assert.DoesNotContain("TRUE", values);
    }

    [Then("該會員以新密碼 {string} 登入應回應 {int}")]
    [Then("該員工以新密碼 {string} 登入應回應 {int}")]
    [Then("該員工以舊密碼 {string} 登入應回應 {int}")]
    public async Task Then以指定密碼登入應回應(string password, int expectedStatus)
    {
        var email = ldap.LastEmployeeEmail!;
        await this.When指定帳密登入(email, password);
        Assert.Equal(expectedStatus, (int)testBase.LastResponse!.StatusCode);
    }

    [Then("該會員的失敗次數應增加 {int} 次")]
    public async Task Then失敗次數增加(int expected)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var throttle = await db.LoginThrottles.SingleAsync(t => t.AccountKey == LoginSubject.Member(memberId).Key);
        Assert.Equal(expected, throttle.FailedCount);
    }

    [Then("該會員的失敗次數應為 {int} 次")]
    public Task Then失敗次數為(int expected) => this.AssertFailureCountAsync(expected);

    [Then("該員工的失敗次數不應增加且不寫登入失敗稽核")]
    [Then("該會員的失敗次數不應增加")]
    public async Task Then失敗次數不變()
    {
        await this.AssertFailureCountAsync(0);
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {AuditLogsTable} WHERE target_id = @id AND action = @action";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "id"; p1.Value = memberId.ToString(); cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "action"; p2.Value = AuditActions.LoginFailed; cmd.Parameters.Add(p2);
        Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
    }

    private async Task AssertFailureCountAsync(int expected)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var throttle = await db.LoginThrottles.SingleOrDefaultAsync(t => t.AccountKey == LoginSubject.Member(memberId).Key);
        Assert.Equal(expected, throttle?.FailedCount ?? 0);
    }

    [Then("應恰好 {int} 次回應 {int}，其餘 {int} 次回應 {int} 且錯誤類型皆為 {string}")]
    public void Then並行結果驗證(int okCount, int okStatus, int failCount, int failStatus, string errorType)
    {
        Assert.Equal(okCount, ldap.ParallelStatuses.Count(s => s == okStatus));
        Assert.Equal(failCount, ldap.ParallelStatuses.Count(s => s == failStatus));
        var failTypes = ldap.ParallelStatuses.Zip(ldap.ParallelErrorTypes)
            .Where(pair => pair.First == failStatus)
            .Select(pair => pair.Second);
        Assert.All(failTypes, t => Assert.Equal(errorType, t));
    }

    [Then("僅成功的那組新密碼能登入成功")]
    public async Task Then僅勝出密碼能登入()
    {
        var winnerPwd = scenarioContext.Get<string>("raceWinnerPassword");
        await this.When指定帳密登入(ldap.LastEmployeeEmail!, winnerPwd);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Then("其他裝置的 Session 應已失效，目前裝置維持登入")]
    public async Task Then其他裝置失效目前維持()
    {
        ldap.SessionCookie = LdapTestContext.ExtractSessionCookie(testBase.LastResponse!) ?? ldap.SessionCookie;
        var reqOther = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        reqOther.Headers.Add("Cookie", ldap.OtherSessionCookie!);
        var resOther = await testBase.Client.SendAsync(reqOther);
        Assert.Equal(HttpStatusCode.Unauthorized, resOther.StatusCode);

        var reqSelf = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        reqSelf.Headers.Add("Cookie", ldap.SessionCookie!);
        var resSelf = await testBase.Client.SendAsync(reqSelf);
        Assert.Equal(HttpStatusCode.OK, resSelf.StatusCode);
    }

    [Then("回應狀態碼應為 200 且 expired 與 changeRequired 皆為 true")]
    public async Task Then密碼狀態皆為True()
    {
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
        var raw = await testBase.LastResponse.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.True(doc.RootElement.GetProperty("expired").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("changeRequired").GetBoolean());
    }

    [Then("應 302 導向會員中心到期密碼頁")]
    public void Then302導向到期密碼頁()
    {
        Assert.Equal(HttpStatusCode.Redirect, testBase.LastResponse!.StatusCode);
        Assert.Contains("password-expired", testBase.LastResponse.Headers.Location?.ToString());
    }

    [Then("LDAP 中該員工的密碼仍為 {string}")]
    [Then("LDAP 中該員工的密碼應為 {string}")]
    public async Task ThenLdap密碼仍為(string expectedPassword)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        using var conn = LdapProbe.Ldap.Connect("127.0.0.1", ldap.Server.Port, ldap.Server.CaDirectory);
        LdapProbe.Ldap.Bind(conn, dn, expectedPassword);
    }

    [Then("資料庫不應寫入密碼變更稽核紀錄，另一台裝置的 Session 仍有效且戳記與鏡像未變")]
    public async Task Then交易回復未寫入()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {AuditLogsTable} WHERE target_id = @id AND action = 'member.password_change'";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "id"; p1.Value = memberId.ToString(); cmd.Parameters.Add(p1);
        Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        if (scenarioContext.TryGetValue("snapshotStamp", out string? stamp))
        {
            Assert.Equal(stamp, m.SecurityStamp);
        }

        if (scenarioContext.TryGetValue("snapshotChangedAt", out DateTimeOffset? changedAt))
        {
            Assert.Equal(changedAt, m.PasswordChangedAt);
        }

        var reqOther = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        reqOther.Headers.Add("Cookie", ldap.OtherSessionCookie!);
        var resOther = await testBase.Client.SendAsync(reqOther);
        Assert.Equal(HttpStatusCode.OK, resOther.StatusCode);
    }

    [Then("兩者回應狀態碼皆應為 {int} 且回應內容完全相同")]
    public void Then忘記密碼回應一致(int expectedStatus)
    {
        var (s1, b1) = scenarioContext.Get<(int, string)>("forgotA");
        var (s2, b2) = scenarioContext.Get<(int, string)>("forgotB");
        Assert.Equal(expectedStatus, s1);
        Assert.Equal(expectedStatus, s2);
        Assert.Equal(b1, b2);
    }

    [Then("系統不應為 {string} 寫入重設密碼驗證權杖")]
    public async Task Then未寫入重設權杖(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.False(await db.VerificationTokens.AnyAsync(t => t.MemberId == member.Id && t.Purpose == VerificationTokenPurpose.PasswordReset));
    }

    [Then("系統應寄給 {string} 內容為「請洽管理員重設」的通知信")]
    public async Task Then寄出請洽管理員通知信(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var mail = await db.OutboxMessages.Where(m => m.ToEmail == email).OrderByDescending(m => m.CreatedAt).FirstAsync();
        Assert.Contains("請洽管理員重設", mail.Body);
    }

    [Then("系統應為該員工派發重設密碼驗證信")]
    public async Task Then派發重設密碼信()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.True(await db.OutboxMessages.AnyAsync(m => m.ToEmail == ldap.LastEmployeeEmail! && m.Subject == "重設您的密碼"));
    }

    [Then("回應內容與正常帳號申請時完全相同")]
    public async Task Then回應內容與正常申請相同()
    {
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
        var actualBody = await testBase.LastResponse.Content.ReadAsStringAsync();
        var baseline = await this.PostJsonAsync("/api/v1/auth/forgot-password", new { email = $"normal-{Guid.NewGuid():N}@1111.com.tw" });
        Assert.Equal(HttpStatusCode.OK, baseline.StatusCode);
        var baselineBody = await baseline.Content.ReadAsStringAsync();
        Assert.Equal(baselineBody, actualBody);
    }

    [Then("該員工資料庫的 EmailVerifiedAt 應已寫入，且密碼登入停用與退避已解除")]
    public async Task Then已標記Email驗證且解除停用()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Id == memberId);
        Assert.NotNull(m.EmailVerifiedAt);
        var throttle = await db.LoginThrottles.SingleOrDefaultAsync(t => t.AccountKey == LoginSubject.Member(memberId).Key);
        Assert.True(throttle is null || (throttle.DisabledAt is null && throttle.FailedCount == 0));
    }

    [Then("該員工的舊 Session 應已失效")]
    public Task Then員工舊Session已失效() => this.Then舊Session已失效();

    [Then("LDAP 中該員工的密碼應仍維持變更前的值")]
    public async Task Then密碼仍維持變更前()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var dn = $"uid={memberId:D},{LdapServer.People}";
        // T3：未到期狀況以本人預期密碼實際 bind 驗證，並確認 pwdReset 非 TRUE；其他狀況確認 pwdChangedTime 未被重設。
        if (scenarioContext.TryGetValue("expectedUnchangedPassword", out string? expectedPwd))
        {
            using var conn = LdapProbe.Ldap.Connect("127.0.0.1", ldap.Server.Port, ldap.Server.CaDirectory);
            LdapProbe.Ldap.Bind(conn, dn, expectedPwd!);
            var resetValues = await ldap.Server.AdminReadAsync(dn, "pwdReset");
            Assert.DoesNotContain("TRUE", resetValues);
            return;
        }

        var changedRaw = (await ldap.Server.AdminReadAsync(dn, "pwdChangedTime")).Single();
        var changedAt = DateTimeOffset.ParseExact(changedRaw, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        if (scenarioContext.TryGetValue("expectedUnchangedPwdTime", out DateTimeOffset expected))
        {
            Assert.Equal(expected, changedAt);
        }
        else
        {
            Assert.True(changedAt < DateTimeOffset.UtcNow.AddDays(-1) || (await ldap.Server.AdminReadAsync(dn, "pwdReset")).Contains("TRUE"));
        }
    }

    // --- SingleBrowserAccount 補充步驟（由 SingleBrowserSteps 實作） ---

    private async Task<HttpResponseMessage> PostJsonAsync(string url, object payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        var sw = Stopwatch.StartNew();
        var res = await testBase.SendAndRecordAsync(req);
        sw.Stop();
        testBase.LastElapsed = sw.Elapsed;
        return res;
    }

    // --- T1 / T8 補充步驟 ---

    [Given("透過計數代理連接 OpenLDAP")]
    public void Given透過計數代理連接()
    {
        ldap.Proxy = new HangingTcpProxy(ldap.Server.Port);
        ldap.Proxy.Start(hangSecondAfterBind: false);
        this._proxyCountBefore = 0;
        var proxyUrl = $"ldaps://127.0.0.1:{ldap.Proxy.Port}";
        ldap.ApplyLdapSettings(testBase.Factory, overrideUrl: proxyUrl);
        testBase.Factory.Services.GetRequiredService<IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue.Url = proxyUrl;
    }

    [When("送出 LDAP 改密碼為 {string} 後立即取消請求的 CancellationToken")]
    public async Task When改密碼中途取消(string newPassword)
    {
        var (memberId, _, oldPwd) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var cts = new CancellationTokenSource();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);

        // 送出 LDAP 寫入當下立即取消請求端 CancellationToken（D2 應以 CancellationToken.None 完成 LDAP 寫入與 DB 提交）
        var changer = CreateCancellingChanger(scope.ServiceProvider, cts);
        await changer.ApplyAsync(member, oldPwd, newPassword, exceptSessionId: null, consume: null, AuditActions.PasswordChange, new { trigger = "voluntary" }, cts.Token);
    }

    private static PasswordChanger CreateCancellingChanger(IServiceProvider services, CancellationTokenSource cts) =>
        ActivatorUtilities.CreateInstance<PasswordChanger>(
            services,
            new CancellingDirectoryAccounts(services.GetRequiredService<IdentityApi.Directories.IDirectoryAccounts>(), cts));

    // #168：不經 AuthController，避免後續查詢重用連線池連線、觸發 session 重置而掩蓋未解鎖（假綠）。
    [When("直接以 changeToken、currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更處理器")]
    public async Task When直接呼叫到期密碼處理器(string currentPassword, string newPassword)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ExpiredPasswordHandler>();
        var result = await handler.ChangeAsync(ldap.ChangeToken!, currentPassword, newPassword, CancellationToken.None);
        Assert.Equal(ExpiredPasswordChangeOutcome.Success, result.Outcome);
    }

    [When("直接以 changeToken、currentPassword {string} 與新密碼 {string} 呼叫到期密碼變更處理器並於寫入 LDAP 時取消請求")]
    public async Task When直接呼叫到期密碼處理器並取消(string currentPassword, string newPassword)
    {
        using var cts = new CancellationTokenSource();
        using var scope = testBase.Factory.Services.CreateScope();
        var handler = ActivatorUtilities.CreateInstance<ExpiredPasswordHandler>(
            scope.ServiceProvider,
            CreateCancellingChanger(scope.ServiceProvider, cts));
        var result = await handler.ChangeAsync(ldap.ChangeToken!, currentPassword, newPassword, cts.Token);
        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(ExpiredPasswordChangeOutcome.Success, result.Outcome);
    }

    private sealed class CancellingDirectoryAccounts(
        IdentityApi.Directories.IDirectoryAccounts inner,
        CancellationTokenSource cts) : IdentityApi.Directories.IDirectoryAccounts
    {
        public Task<DateTimeOffset?> ChangeOwnPasswordAsync(Member member, string currentPassword, string newPassword, CancellationToken cancellationToken)
        {
            cts.Cancel();
            return inner.ChangeOwnPasswordAsync(member, currentPassword, newPassword, cancellationToken);
        }

        public Task<DateTimeOffset?> SetPasswordAsync(Member member, string newPassword, bool mustChange, CancellationToken cancellationToken) =>
            inner.SetPasswordAsync(member, newPassword, mustChange, cancellationToken);

        public Task<IdentityApi.Directories.DirectoryPasswordState> ReadStateAsync(Member member, CancellationToken cancellationToken) =>
            inner.ReadStateAsync(member, cancellationToken);

        public Task<(Guid EntryUuid, DateTimeOffset? PasswordChangedAt)> CreateEmployeeAsync(Guid memberId, string email, string temporaryPassword, CancellationToken cancellationToken) =>
            inner.CreateEmployeeAsync(memberId, email, temporaryPassword, cancellationToken);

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

    [When("寫入成功但讀回 pwdChangedTime 失敗時執行改密碼為 {string}")]
    public async Task When讀回失敗仍改密碼(string newPassword)
    {
        // 使用會在第 2 條連線（讀回 SearchRequest）停止轉送的代理模擬讀回逾時
        ldap.Proxy = new HangingTcpProxy(ldap.Server.Port);
        ldap.Proxy.Start(hangSecondAfterBind: true);
        var opts = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue;
        var originalUrl = opts.Url;
        var originalTimeout = opts.TimeoutSeconds;
        opts.Url = $"ldaps://127.0.0.1:{ldap.Proxy.Port}";
        opts.TimeoutSeconds = 2;

        try
        {
            var (memberId, _, oldPwd) = ldap.Employees[ldap.LastEmployeeEmail!];
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var changer = scope.ServiceProvider.GetRequiredService<PasswordChanger>();
            var member = await db.Members.SingleAsync(m => m.Id == memberId);
            await changer.ApplyAsync(member, oldPwd, newPassword, exceptSessionId: null, consume: null, AuditActions.PasswordChange, new { trigger = "voluntary" }, CancellationToken.None);
            Assert.True(ldap.Proxy.HasHung);
        }
        finally
        {
            opts.Url = originalUrl;
            opts.TimeoutSeconds = originalTimeout;
            ldap.Proxy.Resume();
        }
    }

    [Then("該員工資料庫的 password_changed_at 應已寫入且稽核紀錄已提交")]
    public async Task Then鏡像已寫入且稽核已提交()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == memberId);
        Assert.NotNull(member.PasswordChangedAt);
        await this.Then應有稽核紀錄(AuditActions.PasswordChange);
    }

    [Given("已存在一名 Active 的 LDAP 員工管理員 {string}，LDAP 密碼為 {string}")]
    public Task Given建立Ldap管理員(string email, string password) =>
        ldap.CreateEmployeeAsync(testBase, email, password, emailVerified: true, role: MemberRoles.Admin);

    private async Task<string> IssueSuperAdminTokenAsync()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<Member>>();
        var now = testBase.TimeProvider.GetUtcNow();
        // 共用資料庫下不共用其他情境的 SuperAdmin，避免平行情境停權／降級後讓本情境拿到 403。
        var super = new Member
        {
            Id = Guid.NewGuid(),
            Email = $"super-{Guid.NewGuid():N}@1111.com.tw",
            DisplayName = "SuperAdmin",
            Role = MemberRoles.SuperAdmin,
            Status = MemberStatus.Active,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = now,
            PasswordChangedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        super.PasswordHash = hasher.HashPassword(super, "P@ssw0rd2026!");
        db.Members.Add(super);
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = super.Id,
            ProtectedSecret = "dummy",
            EnabledAt = now,
            CreatedAt = now,
        });

        var session = new Session { Id = Guid.NewGuid(), MemberId = super.Id, AuthMethod = SessionAuthMethods.Password, CreatedAt = now, LastSeenAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return TestJwtIssuer.Create(super.Id, scope: "admin_api", role: MemberRoles.SuperAdmin, sessionId: session.Id.ToString());
    }

    [When("超級管理員嘗試將 {string} 升為 super_admin")]
    public async Task When嘗試升Ldap為SuperAdmin(string email)
    {
        var (memberId, _, _) = ldap.Employees[email];
        var token = await this.IssueSuperAdminTokenAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/administrators/super-admins")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { memberId, currentPassword = "P@ssw0rd2026!" }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        await testBase.SendAndRecordAsync(req);
    }

    [When("超級管理員撤銷 {string} 的管理員權限")]
    public async Task When撤銷Ldap管理員(string email)
    {
        var (memberId, _, _) = ldap.Employees[email];
        var token = await this.IssueSuperAdminTokenAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/administrators/revocations")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { memberId, currentPassword = "P@ssw0rd2026!" }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        await testBase.SendAndRecordAsync(req);
    }

    [Then("{string} 在資料庫中的 role 應為 {string}")]
    public async Task Then資料庫Role應為(string email, string expectedRole)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var m = await db.Members.SingleAsync(x => x.Email == email);
        Assert.Equal(expectedRole, m.Role);
    }

    [When("LDAP 管理員 {string} 在目錄無法使用時停權 {string}")]
    public async Task WhenLdap管理員目錄故障停權(string actorEmail, string targetEmail)
    {
        var opts = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue;
        var origUrl = opts.Url;
        opts.Url = null;
        try
        {
            await this.SendLdapAdminSuspendAsync(actorEmail, targetEmail);
        }
        finally
        {
            opts.Url = origUrl;
        }
    }

    [When("LDAP 管理員 {string} 在密碼鏡像已到期時停權 {string}")]
    public async Task WhenLdap管理員密碼到期停權(string actorEmail, string targetEmail)
    {
        var (actorId, _, _) = ldap.Employees[actorEmail];
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var actor = await db.Members.SingleAsync(m => m.Id == actorId);
            actor.PasswordChangedAt = testBase.TimeProvider.GetUtcNow().AddDays(-181);
            await db.SaveChangesAsync();
        }

        await this.SendLdapAdminSuspendAsync(actorEmail, targetEmail);
    }

    private async Task SendLdapAdminSuspendAsync(string actorEmail, string targetEmail)
    {
        var (actorId, _, actorPwd) = ldap.Employees[actorEmail];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var target = await db.Members.SingleAsync(m => m.Email == targetEmail);
        var now = testBase.TimeProvider.GetUtcNow();
        var session = new Session { Id = Guid.NewGuid(), MemberId = actorId, AuthMethod = SessionAuthMethods.Password, CreatedAt = now, LastSeenAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();

        var token = TestJwtIssuer.Create(actorId, scope: "admin_api", role: MemberRoles.Admin, sessionId: session.Id.ToString());
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/members/suspensions")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { memberId = target.Id, currentPassword = actorPwd, reason = "test" }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        await testBase.SendAndRecordAsync(req);
    }

    [When("該會員以目前 Session 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When目前Session查個人資料()
    {
        var cookie = testBase.LastResponse!.Headers.GetValues("Set-Cookie").First();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        req.Headers.Add("Cookie", cookie.Split(';')[0]);
        return testBase.SendAndRecordAsync(req);
    }

    [Then("回應欄位的 authSource 應為 {string}")]
    public async Task Then回應欄位AuthSource為(string expected)
    {
        var body = await testBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.TryGetProperty("authSource", out var prop), $"回應缺少 authSource 欄位：{body}");
        Assert.Equal(expected, prop.GetString());
    }

    [Then("該會員的到期密碼 advisory lock 應已釋放")]
    public async Task Then到期密碼AdvisoryLock應已釋放()
    {
        var email = ldap.LastEmployeeEmail!;
        var memberId = ldap.Employees[email].MemberId;
        var lockKey = $"expired-pw:{memberId:D}";

        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var cs = new NpgsqlConnectionStringBuilder(dbContext.Database.GetConnectionString())
        {
            Pooling = false,
        }.ConnectionString;
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();

        await using var tryCmd = conn.CreateCommand();
        tryCmd.CommandText = "select pg_try_advisory_lock(hashtext(@lock_key))";
        tryCmd.Parameters.AddWithValue("lock_key", lockKey);
        var acquired = (bool)(await tryCmd.ExecuteScalarAsync())!;

        if (acquired)
        {
            await using var unlockCmd = conn.CreateCommand();
            unlockCmd.CommandText = "select pg_advisory_unlock(hashtext(@lock_key))";
            unlockCmd.Parameters.AddWithValue("lock_key", lockKey);
            await unlockCmd.ExecuteScalarAsync();
        }

        Assert.True(acquired, $"會員 {memberId:D} 的 advisory lock ({lockKey}) 在請求結束後仍被持有，尚未釋放");
    }

    [When("稽核紀錄資料表無法寫入時，使用者以 Email {string} 密碼 {string} 呼叫登入 API")]
    public Task When稽核表異常登入(string email, string password) =>
        this.WithAuditLogsUnavailableAsync(() => this.When指定帳密登入(email, password));

    [When("稽核紀錄資料表無法寫入時，該員工以密碼 {string} 呼叫 POST \\/api\\/v1\\/member\\/sessions\\/logout-all")]
    public Task When稽核表異常重新輸入密碼(string password) =>
        this.WithAuditLogsUnavailableAsync(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { currentPassword = password }), Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("Cookie", ldap.SessionCookie!);
            await testBase.SendAndRecordAsync(req);
        });

    [Then("該員工資料庫的鏡像時間、SecurityStamp、舊 Session 與第三方 Token 皆應未變")]
    public async Task Then鏡像與撤銷皆未變()
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        var snapshotStamp = scenarioContext.Get<string>("syncSnapshotStamp");
        var snapshotChangedAt = scenarioContext.Get<DateTimeOffset?>("syncSnapshotChangedAt");
        var oldSessionId = scenarioContext.Get<Guid>("oldSessionId");
        var oldTokenId = scenarioContext.Get<string>("oldTokenId");

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        Assert.Equal(snapshotStamp, member.SecurityStamp);
        Assert.Equal(snapshotChangedAt, member.PasswordChangedAt);

        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == oldSessionId);
        Assert.Null(session.RevokedAt);

        var tokenManager = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>();
        var token = await tokenManager.FindByIdAsync(oldTokenId);
        Assert.NotNull(token);
        Assert.Equal(OpenIddict.Abstractions.OpenIddictConstants.Statuses.Valid, await tokenManager.GetStatusAsync(token!));
    }

    [Then("該員工應有剛好 {int} 筆 action 為 {string} 的稽核紀錄")]
    public async Task Then應有剛好幾筆稽核紀錄(int expectedCount, string action)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {AuditLogsTable} WHERE target_id = @id AND action = @action";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "id"; p1.Value = memberId.ToString(); cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "action"; p2.Value = action; cmd.Parameters.Add(p2);
        var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        Assert.Equal(expectedCount, count);
    }

    private async Task WithAuditLogsUnavailableAsync(Func<Task> action)
    {
        var (memberId, _, _) = ldap.Employees[ldap.LastEmployeeEmail!];
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
            scenarioContext["syncSnapshotStamp"] = member.SecurityStamp;
            scenarioContext["syncSnapshotChangedAt"] = member.PasswordChangedAt;
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {AuditLogsTable} RENAME TO {AuditLogsTable}_bak;");
        }

        try
        {
            await action();
        }
        finally
        {
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {AuditLogsTable}_bak RENAME TO {AuditLogsTable};");
        }
    }

    [When("該員工以密碼 {string} 呼叫 POST \\/api\\/v1\\/member\\/sessions\\/logout-all")]
    public async Task When重新輸入密碼(string password)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { currentPassword = password }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", ldap.SessionCookie!);
        await testBase.SendAndRecordAsync(req);
    }

    [Then("應有剛好 {int} 筆獨立稽核寫入失敗的錯誤日誌")]
    public void Then獨立稽核日誌(int count) => Assert.Equal(count, testBase.Factory.Logs.Count(entry =>
        entry.Level == Microsoft.Extensions.Logging.LogLevel.Error && entry.Message.StartsWith("獨立稽核紀錄寫入失敗", StringComparison.Ordinal)));
}
