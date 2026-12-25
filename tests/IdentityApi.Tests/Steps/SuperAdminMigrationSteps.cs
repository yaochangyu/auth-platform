extern alias admin;

using System.Text.Json;
using admin::AdminApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #123 的資料 migration：每個情境用自己的資料庫，先停在前一版再套用。
[Binding]
public class SuperAdminMigrationSteps
{
    private readonly string _databaseName = $"superadmin_{Guid.NewGuid():N}";
    private readonly Dictionary<string, Guid> _ids = [];
    private string? _connectionString;

    [AfterScenario]
    public async Task 移除資料庫()
    {
        if (this._connectionString is null)
        {
            return;
        }

        await using (var connection = new NpgsqlConnection(this._connectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }

        await FirstAdminSetupSteps.ExecuteAsync(TestRunHooks.ConnectionString, $"drop database {this._databaseName} with (force)");
    }

    [Given("^資料庫停在超級管理員功能之前的版本，(且已建立稽核資料表|但沒有稽核資料表)$")]
    public async Task Given舊版(string audit)
    {
        await FirstAdminSetupSteps.ExecuteAsync(TestRunHooks.ConnectionString, $"create database {this._databaseName}");
        this._connectionString = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._databaseName }.ConnectionString;
        await using var db = this.Identity();
        await db.GetService<IMigrator>().MigrateAsync("PasswordPolicy");
        if (audit == "且已建立稽核資料表")
        {
            await using var adminDb = this.Admin();
            await adminDb.Database.MigrateAsync();
        }
    }

    [Given("舊版資料庫有下列會員")]
    public async Task Given會員(Table table)
    {
        foreach (var row in table.Rows)
        {
            var id = this._ids[row["Email"]] = Guid.NewGuid();
            var status = (int)Enum.Parse<MemberStatus>(row["狀態"]);
            await FirstAdminSetupSteps.ExecuteAsync(this._connectionString!,
                "insert into members (id, security_stamp, email, display_name, created_at, status, role) "
                + $"values ('{id}', 's', '{row["Email"]}', 'n', now(), {status}, '{row["角色"]}')");
        }
    }

    [When("^套用超級管理員功能的資料庫 migration$")]
    public async Task When套用()
    {
        await using var db = this.Identity();
        await db.Database.MigrateAsync();
    }

    [When("^降回超級管理員功能之前的版本$")]
    public async Task When降版()
    {
        await using var db = this.Identity();
        await db.GetService<IMigrator>().MigrateAsync("PasswordPolicy");
    }

    [Then("舊版資料庫中各會員的角色應為")]
    public async Task Then角色(Table table)
    {
        await using var db = this.Identity();
        foreach (var row in table.Rows)
        {
            Assert.Equal(row["角色"], await db.Members.Where(member => member.Email == row["Email"]).Select(member => member.Role).SingleAsync());
        }
    }

    [Then("舊版資料庫應有 1 筆 \"super_admin.migrate\" 稽核，涵蓋 \"([^\"]*)\"")]
    public async Task Then稽核(string emails)
    {
        await using var db = this.Admin();
        var log = Assert.Single(await db.AuditLogs.AsNoTracking().ToListAsync());
        Assert.Equal("super_admin.migrate", log.Action);
        Assert.Equal(Guid.Empty, log.ActorMemberId);
        Assert.Equal("system", log.TargetType);
        Assert.Equal("members", log.TargetId);
        Assert.Equal("system", log.ClientIp);
        var details = JsonDocument.Parse(log.DetailsJson!).RootElement;
        var expected = emails.Split('、').Select(email => this._ids[email]).Order().ToList();
        Assert.Equal(expected.Count, details.GetProperty("count").GetInt32());
        Assert.Equal(expected, details.GetProperty("memberIds").EnumerateArray().Select(element => element.GetGuid()).Order());
    }

    [Then("舊版資料庫的稽核紀錄應有 0 筆")]
    public async Task Then沒有稽核()
    {
        await using var db = this.Admin();
        Assert.Empty(await db.AuditLogs.AsNoTracking().ToListAsync());
    }

    private IdentityApiDbContext Identity() => new(new DbContextOptionsBuilder<IdentityApiDbContext>()
        .UseNpgsql(this._connectionString).UseSnakeCaseNamingConvention().Options);

    private AdminApiDbContext Admin() => new(new DbContextOptionsBuilder<AdminApiDbContext>()
        .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
        .UseSnakeCaseNamingConvention().Options);
}
