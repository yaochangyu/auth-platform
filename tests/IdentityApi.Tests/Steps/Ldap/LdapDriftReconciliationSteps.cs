extern alias admin;
extern alias developer;

using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapDriftReconciliationSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap)
{
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";
    private readonly string _databaseName = $"ldap_drift_{Guid.NewGuid():N}";
    private string? _connectionString;
    private readonly Dictionary<string, (Guid Id, string Stamp, Guid SessionId, DateTimeOffset? MirrorChangedAt)> _employees = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, (string ClientId, string RefreshToken)> _refreshTokens = new();
    private readonly List<(Guid Id, string Stamp, Guid SessionId)> _controls = [];
    private Guid? _adminId;
    private string? _orphanUid;
    private string? _orphanDn;
    private int _completedLogCount;
    private int _skippedLogCount;
    private int _abortedLogCount;
    private NpgsqlConnection? _advisoryLockConn;

    [Given("隔離環境啟動的測試伺服器、OpenLDAP 與假時鐘")]
    public async Task GivenServerWithFakeClock()
    {
        await ldap.EnsureServerAsync(isolated: true);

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

        await testBase.StartAsync(factory =>
        {
            factory.Settings["Ldap:ReconciliationEnabled"] = "true";
            ldap.ApplyLdapSettings(factory);
        }, this._connectionString);
    }

    [AfterScenario("ldap-drift-sync")]
    public async Task CleanupAsync()
    {
        if (this._advisoryLockConn is not null)
        {
            await this._advisoryLockConn.DisposeAsync();
            this._advisoryLockConn = null;
        }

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

    [Given("定期比對對照組已存在兩邊一致的 LDAP 員工 {string} 與資料庫會員 {string}，各有有效 Session")]
    public async Task GivenControlGroup(string empEmail, string dbEmail)
    {
        var (empId, _) = await ldap.CreateEmployeeAsync(testBase, empEmail, "Ld@pPass2026!", status: MemberStatus.Active);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        var now = testBase.TimeProvider.GetUtcNow();

        var emp = await db.Members.AsNoTracking().SingleAsync(m => m.Id == empId);
        var empSid = Guid.NewGuid();
        db.Sessions.Add(new Session { Id = empSid, MemberId = empId, CreatedAt = now, LastSeenAt = now });
        this._controls.Add((empId, emp.SecurityStamp, empSid));

        var dbUser = new Member
        {
            Id = Guid.NewGuid(),
            Email = dbEmail,
            DisplayName = "Control DB",
            Status = MemberStatus.Active,
            Role = MemberRoles.Member,
            AuthSource = AuthSources.Database,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = now,
            PasswordChangedAt = now,
            CreatedAt = now,
        };
        dbUser.PasswordHash = hasher.HashPassword(dbUser, "P@ssw0rd2026!");
        db.Members.Add(dbUser);
        var dbSid = Guid.NewGuid();
        db.Sessions.Add(new Session { Id = dbSid, MemberId = dbUser.Id, CreatedAt = now, LastSeenAt = now });
        this._controls.Add((dbUser.Id, dbUser.SecurityStamp, dbSid));

        await db.SaveChangesAsync();
    }

    [Given("定期比對測試已存在超級管理員 {string}，密碼為 {string}")]
    public async Task GivenDriftSuperAdmin(string email, string password)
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
        this._adminId = member.Id;
    }

    [Given("定期比對測試已存在 Active LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public Task GivenActiveEmployee(string email, string password) =>
        this.SeedEmployeeAsync(email, password, MemberStatus.Active);

    [Given("定期比對測試已存在 Suspended LDAP 員工但 OpenLDAP 尚未有 pwdEndTime：{string}，LDAP 密碼為 {string}")]
    public Task GivenSuspendedWithoutEndTime(string email, string password) =>
        this.SeedEmployeeAsync(email, password, MemberStatus.Suspended);

    [Given("定期比對測試已存在 Suspended LDAP 員工並已設 pwdEndTime：{string}，LDAP 密碼為 {string}")]
    public async Task GivenSuspendedWithEndTime(string email, string password)
    {
        await this.SeedEmployeeAsync(email, password, MemberStatus.Suspended);
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        await ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: 20000101000000Z\n");
    }

    [Given("該員工在平台持有有效登入 Session 且資料庫 Email 被直接改為非 ASCII 的 {string}")]
    public async Task GivenEmployeeWithNonAsciiEmailInDb(string nonAsciiEmail)
    {
        var email = this._employees.Keys.Last();
        await this.AddSessionAsync(email, withRefreshToken: false);
        var id = this._employees[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await db.Database.ExecuteSqlAsync($"update members set email = {nonAsciiEmail} where id = {id}");
    }

    private async Task SeedEmployeeAsync(string email, string password, MemberStatus status)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, status: status);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        this._employees[email] = (memberId, member.SecurityStamp, Guid.Empty, changedAt);
    }

    [Given("該員工在平台持有有效登入 Session")]
    public Task GivenEmployeeSession() => this.AddSessionAsync(this._employees.Keys.Last(), withRefreshToken: false);

    [Given("該員工在平台持有有效登入 Session 與第三方 Refresh Token")]
    public Task GivenEmployeeSessionAndToken() => this.AddSessionAsync(this._employees.Keys.Last(), withRefreshToken: true);

    private async Task AddSessionAsync(string email, bool withRefreshToken)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var sid = Guid.NewGuid();
        db.Sessions.Add(new Session { Id = sid, MemberId = info.Id, CreatedAt = now, LastSeenAt = now });
        await db.SaveChangesAsync();
        this._employees[email] = (info.Id, info.Stamp, sid, info.MirrorChangedAt);
        if (withRefreshToken)
        {
            var rt = await LdapEmployeeManagementSteps.SeedThirdPartyRefreshTokenAsync(testBase.Factory, scope.ServiceProvider, email, "Ld@pPass2026!", info.Id);
            this._refreshTokens[info.Id] = rt;
        }
    }

    [Given("推進前以 {string} 與密碼 {string} 向定期比對測試 OpenLDAP bind 應成功")]
    public void GivenBindSucceedsBefore(string email, string password)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        using var conn = ldap.Server.Bind(dn, password);
    }

    [Given("平台外於 OpenLDAP 存在資料庫沒有的孤兒條目 {string}")]
    public async Task GivenOrphanEntry(string email)
    {
        var orphanId = Guid.NewGuid();
        this._orphanUid = orphanId.ToString("D");
        var dn = $"uid={this._orphanUid},{LdapServer.People}";
        this._orphanDn = dn;
        await Cli.RunAsync(
            "docker",
            ["exec", "-i", ldap.Server.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"],
            $"dn: {dn}\nobjectClass: inetOrgPerson\nuid: {this._orphanUid}\ncn: {email}\nsn: Orphan\nmail: {email}\nuserPassword: Orphan@2026!\n");
    }

    [Given("平台外於 OpenLDAP 存在 uid 為 {string} 的條目")]
    public Task GivenNonGuidEntry(string uid)
    {
        var dn = $"uid={uid},{LdapServer.People}";
        return Cli.RunAsync(
            "docker",
            ["exec", "-i", ldap.Server.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"],
            $"dn: {dn}\nobjectClass: inetOrgPerson\nuid: {uid}\ncn: NonGuid\nsn: NonGuid\nmail: nonguid@1111.com.tw\nuserPassword: NonGuid@2026!\n");
    }

    [When("OpenLDAP ACL 禁止服務帳號讀取 entryUUID")]
    public Task WhenDenyEntryUuidAcl() =>
        ldap.Server.AdminModifyAsync(
            $"dn: olcDatabase={{1}}mdb,cn=config\nchangetype: modify\nadd: olcAccess\nolcAccess: {{1}}to attrs=entryUUID by dn.exact=\"{LdapServer.ServiceDn}\" none\n");

    [Given("另一條資料庫連線已持有定期比對 advisory lock")]
    public async Task GivenAdvisoryLockHeld()
    {
        this._advisoryLockConn = new NpgsqlConnection(this._connectionString);
        await this._advisoryLockConn.OpenAsync();
        await using var cmd = this._advisoryLockConn.CreateCommand();
        cmd.CommandText = "SELECT pg_advisory_lock(hashtext('ldap-reconciliation'))";
        await cmd.ExecuteNonQueryAsync();
    }

    [When("釋放定期比對 advisory lock")]
    public async Task WhenReleaseAdvisoryLock()
    {
        if (this._advisoryLockConn is null) return;
        await using (var cmd = this._advisoryLockConn.CreateCommand())
        {
            cmd.CommandText = "SELECT pg_advisory_unlock(hashtext('ldap-reconciliation'))";
            await cmd.ExecuteNonQueryAsync();
        }
        NpgsqlConnection.ClearPool(this._advisoryLockConn);
        await this._advisoryLockConn.DisposeAsync();
        this._advisoryLockConn = null;
    }

    [When("定期比對測試由 {string} 重設員工 {string} 的密碼")]
    public async Task WhenResetViaAdminApi(string _, string targetEmail)
    {
        Assert.NotNull(this._adminId);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var sid = Guid.NewGuid();
        db.Sessions.Add(new Session { Id = sid, MemberId = this._adminId!.Value, CreatedAt = now, LastSeenAt = now });
        await db.SaveChangesAsync();

        var token = TestJwtIssuer.Create(this._adminId!.Value, AuthScopes.AdminApi, sessionId: sid.ToString("N"), role: MemberRoles.SuperAdmin);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/employees/password-resets")
        {
            Content = JsonContent.Create(new { memberId = this._employees[targetEmail].Id, currentPassword = "P@ssw0rd2026!" }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await testBase.Client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
    }

    [When("平台外直接於 OpenLDAP 修改 {string} 的密碼為 {string}")]
    public async Task WhenOutsideChangePassword(string email, string newPassword)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var newer = DateTimeOffset.UtcNow.AddMinutes(2).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        await ldap.Server.AdminModifyAsync(
            $"dn: {dn}\nchangetype: modify\nreplace: userPassword\nuserPassword: {newPassword}\n-\nreplace: pwdChangedTime\npwdChangedTime: {newer}\n");
    }

    [When("平台外直接於 OpenLDAP 再次修改 {string} 的密碼為 {string}（pwdChangedTime 較前次更新）")]
    public async Task WhenOutsideChangePasswordAgain(string email, string newPassword)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var currentRaw = (await ldap.Server.AdminReadAsync(dn, "pwdChangedTime")).Single();
        var current = DateTimeOffset.ParseExact(currentRaw, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        var evenNewer = (current > DateTimeOffset.UtcNow.AddMinutes(2) ? current : DateTimeOffset.UtcNow.AddMinutes(2))
            .AddMinutes(2)
            .ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        await ldap.Server.AdminModifyAsync(
            $"dn: {dn}\nchangetype: modify\nreplace: userPassword\nuserPassword: {newPassword}\n-\nreplace: pwdChangedTime\npwdChangedTime: {evenNewer}\n");
    }

    [When("平台外直接於 OpenLDAP 刪除 {string} 的條目")]
    public Task WhenOutsideDeleteEntry(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        return Cli.RunAsync("docker", ["exec", ldap.Server.Id, "ldapdelete", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", dn]);
    }

    [When("平台外刪除 {string} 並以相同 uid 重建 mail 為 {string} 的條目")]
    public async Task WhenOutsideRecreateSameUid(string email, string newMail)
    {
        var uid = this._employees[email].Id.ToString("D");
        var dn = $"uid={uid},{LdapServer.People}";
        await Cli.RunAsync("docker", ["exec", ldap.Server.Id, "ldapdelete", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", dn]);
        await Cli.RunAsync(
            "docker",
            ["exec", "-i", ldap.Server.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"],
            $"dn: {dn}\nobjectClass: inetOrgPerson\nuid: {uid}\ncn: {newMail}\nsn: Recreated\nmail: {newMail}\nuserPassword: Recreated@2026!\n");
    }

    [When("平台外直接於 OpenLDAP 為 {string} 加上 pwdEndTime")]
    public Task WhenOutsideAddPwdEndTime(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        return ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: 20000101000000Z\n");
    }

    [When("平台外直接於 OpenLDAP 將 {string} 的 mail 改為 {string}")]
    public Task WhenOutsideChangeMail(string email, string wrongMail)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        return ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: mail\nmail: {wrongMail}\n");
    }

    [When("定期比對測試停止 OpenLDAP 服務")]
    public Task WhenStopLdap() => ldap.Server.StopAsync();

    [When("為 {string} 建立新的登入 Session 後再推進定期比對假時鐘 {int} 分鐘並等待完成")]
    public async Task WhenAddNewSessionAndAdvance(string email, int minutes)
    {
        await this.AddSessionAsync(email, withRefreshToken: false);
        await this.WhenAdvanceClockAndWait(minutes);
    }

    [When("記錄 {string} 目前的 SecurityStamp，不建立新的 Session")]
    public async Task WhenRecordStampWithoutSession(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.Sessions.AnyAsync(s => s.MemberId == info.Id && s.RevokedAt == null));
        var stamp = await db.Members.Where(m => m.Id == info.Id).Select(m => m.SecurityStamp).SingleAsync();
        this._employees[email] = (info.Id, stamp, info.SessionId, info.MirrorChangedAt);
    }

    [Then("定期比對後 {string} 的 SecurityStamp 應已再度輪替")]
    public async Task ThenSecurityStampRotatedAgain(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var currentStamp = (await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id)).SecurityStamp;
        Assert.NotEqual(info.Stamp, currentStamp);
    }

    [When("記錄 {string} 目前的 SecurityStamp 並建立新的登入 Session")]
    public async Task WhenRecordStampAndAddSession(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id);
        this._employees[email] = (info.Id, member.SecurityStamp, info.SessionId, info.MirrorChangedAt);
        await this.AddSessionAsync(email, withRefreshToken: false);
    }

    [When("未再修改密碼即推進定期比對假時鐘 {int} 分鐘並等待完成")]
    public Task WhenAdvanceWithoutPasswordChange(int minutes) => this.WhenAdvanceClockAndWait(minutes);

    [When("推進定期比對假時鐘 {int} 分鐘並等待完成")]
    public async Task WhenAdvanceClockAndWait(int minutes) =>
        this._completedLogCount = await this.AdvanceAndWaitLogAsync(minutes, "定期比對完成", this._completedLogCount);

    [When("推進定期比對假時鐘 {int} 分鐘並等待略過")]
    public async Task WhenAdvanceClockAndWaitSkip(int minutes) =>
        this._skippedLogCount = await this.AdvanceAndWaitLogAsync(minutes, "定期比對略過：", this._skippedLogCount);

    [When("推進定期比對假時鐘 {int} 分鐘並等待中止")]
    public async Task WhenAdvanceClockAndWaitAbort(int minutes) =>
        this._abortedLogCount = await this.AdvanceAndWaitLogAsync(minutes, "定期比對中止：", this._abortedLogCount);

    private async Task<int> AdvanceAndWaitLogAsync(int minutes, string marker, int currentCount)
    {
        var expectedCount = currentCount + 1;
        testBase.TimeProvider.Advance(TimeSpan.FromMinutes(minutes));

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var count = testBase.Factory.Logs.Count(entry => entry.Message.Contains(marker, StringComparison.Ordinal));
            if (count >= expectedCount)
            {
                return count;
            }
            await Task.Delay(100);
        }

        Assert.Fail($"等候定期比對背景工作「{marker}」日誌逾時（預期 >= {expectedCount} 筆，實際 {currentCount} 筆）");
        return currentCount;
    }

    [Then("定期比對後 {string} 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替")]
    public async Task ThenSessionAndTokenRevoked(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == info.SessionId);
        Assert.NotNull(session.RevokedAt);
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id);
        Assert.NotEqual(info.Stamp, member.SecurityStamp);

        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var count = 0;
        await foreach (var tok in tokens.FindBySubjectAsync(info.Id.ToString()))
        {
            count++;
            Assert.Equal(Statuses.Revoked, await tokens.GetStatusAsync(tok));
        }
        Assert.True(count > 0);
        if (this._refreshTokens.TryGetValue(info.Id, out var rt))
        {
            var resp = await testBase.Client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = rt.ClientId,
                ["refresh_token"] = rt.RefreshToken,
            }));
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, resp.StatusCode);
        }
    }

    [Then("定期比對後 {string} 的舊 Session 應已失效且 SecurityStamp 已輪替")]
    [Then("定期比對後 {string} 的最新 Session 應已失效")]
    [Then("定期比對後 {string} 的最新 Session 應已失效且 SecurityStamp 已再度輪替")]
    public async Task ThenSessionRevokedAndStampRotated(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == info.SessionId);
        Assert.NotNull(session.RevokedAt);
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id);
        Assert.NotEqual(info.Stamp, member.SecurityStamp);
    }

    [Then("定期比對後 {string} 的最新 Session 應仍有效且 SecurityStamp 未變")]
    public async Task ThenSessionStillActiveAndStampUnchanged(string email)
    {
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == info.SessionId);
        Assert.Null(session.RevokedAt);
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id);
        Assert.Equal(info.Stamp, member.SecurityStamp);
    }

    private AdminApiDbContext CreateAdminDbContext() =>
        new(new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(this._connectionString, n => n.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options);

    [Then("定期比對後 {string} 的最新 Session 應仍有效且無 {string} 稽核")]
    public async Task ThenSessionActiveAndNoDriftAudit(string email, string action)
    {
        await this.ThenSessionStillActiveAndStampUnchanged(email);
        var memberId = this._employees[email].Id.ToString("D");
        await using var admDb = this.CreateAdminDbContext();
        Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action && l.TargetId == memberId));
    }

    [Then("定期比對後 {string} 的資料庫鏡像 PasswordChangedAt 應已更新為與 OpenLDAP 一致")]
    public async Task ThenMirrorUpdated(string email)
    {
        var info = this._employees[email];
        var dn = $"uid={info.Id:D},{LdapServer.People}";
        var ldapRaw = (await ldap.Server.AdminReadAsync(dn, "pwdChangedTime")).Single();
        var ldapTime = DateTimeOffset.ParseExact(ldapRaw, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == info.Id);
        Assert.Equal(ldapTime, member.PasswordChangedAt);
    }

    [Then("定期比對後應有 {int} 筆 {string} 稽核紀錄，對象為 {string} 且 reason 為 {string}")]
    public async Task ThenDriftAuditLogWithReason(int count, string action, string email, string expectedReason)
    {
        var memberId = this._employees[email].Id.ToString("D");
        await using var db = this.CreateAdminDbContext();
        var logs = await db.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == memberId).ToListAsync();
        Assert.Equal(count, logs.Count);
        foreach (var log in logs)
        {
            Assert.Equal(Guid.Empty, log.ActorMemberId);
            Assert.Equal("system", log.ClientIp);
            using var doc = JsonDocument.Parse(log.DetailsJson!);
            Assert.Equal(expectedReason, doc.RootElement.GetProperty("reason").GetString());
            Assert.Equal("ldap", doc.RootElement.GetProperty("authSource").GetString());
        }
    }

    [Then("定期比對後 {string} 的最新 Session 應已失效且有 {int} 筆 {string} 稽核")]
    public async Task ThenSessionRevokedAndDriftAuditCount(string email, int count, string action)
    {
        await this.ThenSessionRevokedAndStampRotated(email);
        var memberId = this._employees[email].Id.ToString("D");
        await using var admDb = this.CreateAdminDbContext();
        Assert.Equal(count, await admDb.AuditLogs.AsNoTracking().CountAsync(l => l.Action == action && l.TargetId == memberId));
    }

    [Then("定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 {string} 稽核")]
    public async Task ThenControlGroupUnchanged(string action)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        await using var admDb = this.CreateAdminDbContext();
        foreach (var (id, stamp, sid) in this._controls)
        {
            var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sid);
            Assert.Null(session.RevokedAt);
            var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == id);
            Assert.Equal(stamp, member.SecurityStamp);
            Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action && l.TargetId == id.ToString("D")));
        }
    }

    [Then("定期比對後應無 {string} 稽核紀錄")]
    public async Task ThenNoDriftAuditAtAll(string action)
    {
        await using var admDb = this.CreateAdminDbContext();
        Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action));
    }

    [Then("定期比對後 {string} 的資料庫狀態應維持 {string}")]
    public async Task ThenStatusRemains(string email, string expectedStatus)
    {
        var memberId = this._employees[email].Id;
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        Assert.Equal(Enum.Parse<MemberStatus>(expectedStatus), member.Status);
    }

    [Then("定期比對後 OpenLDAP 不應自動重建 {string} 的條目")]
    public async Task ThenEntryNotRecreated(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ldap.Server.AdminReadAsync(dn, "entryUUID"));
        Assert.Contains("No such object (32)", ex.Message);
    }

    [Then("定期比對後該重建條目的 mail 仍應為 {string} 且無 pwdEndTime")]
    public async Task ThenRecreatedEntryNotModified(string expectedMail)
    {
        var info = this._employees.Values.Last();
        var dn = $"uid={info.Id:D},{LdapServer.People}";
        var mails = await ldap.Server.AdminReadAsync(dn, "mail");
        Assert.Single(mails);
        Assert.Equal(expectedMail, mails[0]);
        Assert.Empty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
    }

    [Then("定期比對後 OpenLDAP 中 {string} 應已補寫 pwdEndTime")]
    public async Task ThenPwdEndTimeWritten(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        Assert.NotEmpty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
    }

    [Then("定期比對後 OpenLDAP 中 {string} 仍應保留 pwdEndTime")]
    public async Task ThenPwdEndTimePreserved(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        Assert.NotEmpty(await ldap.Server.AdminReadAsync(dn, "pwdEndTime"));
    }

    [Then("以 {string} 與密碼 {string} 向定期比對測試 OpenLDAP bind 應因帳密錯誤 {int} 失敗")]
    public void ThenDriftBindFails49(string email, string password, int errorCode)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var ex = Assert.Throws<LdapException>(() =>
        {
            using var conn = ldap.Server.Bind(dn, password);
        });
        Assert.Equal(errorCode, ex.ErrorCode);
    }

    [Then("定期比對後 OpenLDAP 中該員工的 mail 應恰好為 {string}")]
    public async Task ThenMailOverwritten(string expectedMail)
    {
        var dn = $"uid={this._employees[expectedMail].Id:D},{LdapServer.People}";
        var mails = await ldap.Server.AdminReadAsync(dn, "mail");
        Assert.Single(mails);
        Assert.Equal(expectedMail, mails[0]);
    }

    [Then("定期比對後資料庫不應存在 Email 為 {string} 的會員")]
    public async Task ThenOrphanNotInDb(string email)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.Members.AsNoTracking().AnyAsync(m => EF.Functions.ILike(m.Email, email)));
    }

    [Then("定期比對後 OpenLDAP 仍應保留孤兒條目 {string}")]
    public async Task ThenOrphanPreservedInLdap(string email)
    {
        Assert.NotNull(this._orphanDn);
        var mails = await ldap.Server.AdminReadAsync(this._orphanDn!, "mail");
        Assert.Single(mails);
        Assert.Equal(email, mails[0]);
    }

    [Then("定期比對後應有包含孤兒條目 uid 的警告日誌且無 {string} 稽核")]
    public async Task ThenOrphanWarningLogged(string action)
    {
        Assert.NotNull(this._orphanUid);
        Assert.Contains(
            testBase.Factory.Logs,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains(this._orphanUid!, StringComparison.OrdinalIgnoreCase));
        await using var admDb = this.CreateAdminDbContext();
        Assert.False(await admDb.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == action));
    }

    [Then("定期比對後應有略過無效 RDN 的警告日誌且不含 {string}")]
    public void ThenInvalidRdnWarningLoggedWithoutRawDn(string forbiddenUid)
    {
        Assert.Contains(
            testBase.Factory.Logs,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("GUID", StringComparison.OrdinalIgnoreCase));
        Assert.All(
            testBase.Factory.Logs,
            entry => Assert.False(entry.ContainsText(forbiddenUid), $"日誌不應包含原始無效 RDN {forbiddenUid}：{entry.Message}"));
    }

    [When("稽核表無法寫入時，以 {string} 與密碼 {string} 登入回傳 {int}")]
    public async Task WhenLoginWithAuditUnavailable(string email, string password, int expectedStatus)
    {
        await using (var admDb = this.CreateAdminDbContext())
        {
            await admDb.Database.ExecuteSqlRawAsync("ALTER TABLE audit_logs RENAME TO audit_logs_bak;");
        }

        try
        {
            var resp = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
            Assert.Equal(expectedStatus, (int)resp.StatusCode);
        }
        finally
        {
            await using var admDb = this.CreateAdminDbContext();
            await admDb.Database.ExecuteSqlRawAsync("ALTER TABLE audit_logs_bak RENAME TO audit_logs;");
        }
    }

    [When("稽核恢復後推進定期比對假時鐘 {int} 分鐘並等待完成")]
    public Task WhenAuditRecoveredAndAdvanceClock(int minutes) =>
        this.WhenAdvanceClockAndWait(minutes);
}
