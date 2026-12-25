extern alias admin;
extern alias developer;

using System.Globalization;
using admin::AdminApi.Infrastructure;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.LdapLogin;

[Binding]
public sealed class LdapDriftReconciliationSteps(
    PostgreSqlTestBase testBase,
    LdapTestContext ldap)
{
    private readonly string _databaseName = $"ldap_drift_{Guid.NewGuid():N}";
    private string? _connectionString;
    private readonly Dictionary<string, (Guid Id, string Stamp, Guid SessionId, DateTimeOffset? MirrorChangedAt)> _employees = new(StringComparer.OrdinalIgnoreCase);
    private string? _orphanDn;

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

        await testBase.StartAsync(factory => ldap.ApplyLdapSettings(factory), this._connectionString);
    }

    [AfterScenario("ldap-drift-sync")]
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

    [Given("定期比對測試已存在 Active LDAP 員工 {string}，LDAP 密碼為 {string}")]
    public Task GivenActiveEmployee(string email, string password) =>
        this.SeedEmployeeAsync(email, password, MemberStatus.Active);

    [Given("定期比對測試已存在 Suspended LDAP 員工但 OpenLDAP 尚未有 pwdEndTime：{string}，LDAP 密碼為 {string}")]
    public Task GivenSuspendedWithoutEndTime(string email, string password) =>
        this.SeedEmployeeAsync(email, password, MemberStatus.Suspended);

    private async Task SeedEmployeeAsync(string email, string password, MemberStatus status)
    {
        var (memberId, changedAt) = await ldap.CreateEmployeeAsync(testBase, email, password, status: status);
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(m => m.Id == memberId);
        this._employees[email] = (memberId, member.SecurityStamp, Guid.Empty, changedAt);
    }

    [Given("該員工在平台持有有效登入 Session")]
    public async Task GivenEmployeeSession()
    {
        var email = this._employees.Keys.Last();
        var info = this._employees[email];
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var sid = Guid.NewGuid();
        db.Sessions.Add(new Session
        {
            Id = sid,
            MemberId = info.Id,
            CreatedAt = now,
            LastSeenAt = now,
        });
        await db.SaveChangesAsync();
        this._employees[email] = (info.Id, info.Stamp, sid, info.MirrorChangedAt);
    }

    [Given("平台外於 OpenLDAP 存在資料庫沒有的孤兒條目 {string}")]
    public async Task GivenOrphanEntry(string email)
    {
        var orphanId = Guid.NewGuid();
        var dn = $"uid={orphanId:D},{LdapServer.People}";
        this._orphanDn = dn;
        await Cli.RunAsync(
            "docker",
            ["exec", "-i", ldap.Server.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"],
            $"dn: {dn}\nobjectClass: inetOrgPerson\nuid: {orphanId:D}\ncn: {email}\nsn: Orphan\nmail: {email}\nuserPassword: Orphan@2026!\n");
    }

    [When("平台外直接於 OpenLDAP 修改 {string} 的密碼為 {string}")]
    public async Task WhenOutsideChangePassword(string email, string newPassword)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var newer = DateTimeOffset.UtcNow.AddMinutes(2).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        await ldap.Server.AdminModifyAsync(
            $"dn: {dn}\nchangetype: modify\nreplace: userPassword\nuserPassword: {newPassword}\n-\nreplace: pwdChangedTime\npwdChangedTime: {newer}\n");
    }

    [When("平台外直接於 OpenLDAP 刪除 {string} 的條目")]
    public Task WhenOutsideDeleteEntry(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        return Cli.RunAsync("docker", ["exec", ldap.Server.Id, "ldapdelete", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", dn]);
    }

    [When("平台外直接於 OpenLDAP 為 {string} 加上 pwdEndTime")]
    public Task WhenOutsideAddPwdEndTime(string email)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        var endTime = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
        return ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: pwdEndTime\npwdEndTime: {endTime}\n");
    }

    [When("平台外直接於 OpenLDAP 將 {string} 的 mail 改為 {string}")]
    public Task WhenOutsideChangeMail(string email, string wrongMail)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        return ldap.Server.AdminModifyAsync($"dn: {dn}\nchangetype: modify\nreplace: mail\nmail: {wrongMail}\n");
    }

    [When("推進定期比對假時鐘 {int} 分鐘")]
    public async Task WhenAdvanceClock(int minutes)
    {
        testBase.TimeProvider.Advance(TimeSpan.FromMinutes(minutes));
        // 給背景工作短暫執行時間；步驟 1 尚未實作時不會無限等待。
        await Task.Delay(500);
    }

    [Then("定期比對後 {string} 的舊 Session 應已失效且 SecurityStamp 已輪替")]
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

    [Then("定期比對後應有 {int} 筆 {string} 稽核紀錄，對象為 {string}")]
    public async Task ThenDriftAuditLog(int count, string action, string email)
    {
        var memberId = this._employees[email].Id.ToString("D");
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        var logs = await db.AuditLogs.AsNoTracking().Where(l => l.Action == action && l.TargetId == memberId).ToListAsync();
        Assert.Equal(count, logs.Count);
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
        await Assert.ThrowsAnyAsync<Exception>(() => ldap.Server.AdminReadAsync(dn, "entryUUID"));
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

    [Then("以 {string} 與密碼 {string} 向定期比對測試 OpenLDAP bind 應失敗")]
    public void ThenDriftBindFails(string email, string password)
    {
        var dn = $"uid={this._employees[email].Id:D},{LdapServer.People}";
        Assert.ThrowsAny<Exception>(() =>
        {
            using var conn = ldap.Server.Bind(dn, password);
        });
    }

    [Then("定期比對後 OpenLDAP 中該員工的 mail 應已覆寫回 {string}")]
    public async Task ThenMailOverwritten(string expectedMail)
    {
        var dn = $"uid={this._employees[expectedMail].Id:D},{LdapServer.People}";
        var mails = await ldap.Server.AdminReadAsync(dn, "mail");
        Assert.Contains(expectedMail, mails);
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
        Assert.Contains(email, mails);
    }
}
