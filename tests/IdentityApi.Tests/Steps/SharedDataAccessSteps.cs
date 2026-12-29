using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 角色鎖、稽核寫入與稽核表檢查的保護（#216）。一律作用在目前受測主機的資料庫，各 feature 共用。
[Binding]
public class SharedDataAccessSteps(PostgreSqlTestBase testBase)
{
    private string ConnectionString
    {
        get
        {
            using var scope = testBase.Factory.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.GetConnectionString()!;
        }
    }

    // integer 版本比內建的 bigint 版本更符合 hashtext 的回傳型別，只攔角色鎖，其他鎖照常。
    [Given("目前資料庫取得角色鎖會失敗")]
    public Task Given角色鎖失敗() => this.OnRoleLockAsync("raise exception 'lock rejected';");

    // 在取鎖那一刻改掉操作者角色：鎖後的重查看得到才會拒絕；沒取這把鎖、或先查後鎖都會放行。
    [Given("取得角色鎖的當下把 {string} 改為 {string}")]
    public Task Given取鎖當下改角色(string email, string role) =>
        this.OnRoleLockAsync($"update members set role = '{role}' where email = '{email}';");

    [Given("寫入資料表 {string} 會被拒絕")]
    [When("寫入資料表 {string} 開始被拒絕")]
    public Task Given拒絕寫入(string table) => this.ExecuteAsync($"""
        create function reject_{table}_216() returns trigger language plpgsql as $$ begin raise exception 'write rejected'; end $$;
        create trigger reject_{table}_216 before insert on {table} for each row execute function reject_{table}_216();
        """);

    [When("資料表 {string} 恢復可寫入")]
    public Task When恢復寫入(string table) => this.ExecuteAsync($"drop function reject_{table}_216() cascade");

    [Given("稽核資料表只存在於搜尋路徑上的其他 schema")]
    public async Task Given稽核表在其他Schema()
    {
        var connectionString = this.ConnectionString;
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        await this.ExecuteAsync($"""
            create schema shadow;
            alter table audit_logs set schema shadow;
            alter database "{database}" set search_path = shadow, public;
            """);
        // search_path 只套用到新連線。
        NpgsqlConnection.ClearAllPools();
    }

    [Given("受測伺服器看到的直接連線來源位址為 {string}")]
    public void Given直接來源(string address) => testBase.Factory.RemoteIp = IPAddress.Parse(address);

    [Then("稽核紀錄 {string} 逐欄應為")]
    public async Task Then逐欄(string action, DataTable table)
    {
        var expected = table.Rows.ToDictionary(row => row["欄位"], row => row["值"]);
        await using var connection = new NpgsqlConnection(this.ConnectionString);
        await connection.OpenAsync();
        var values = new Dictionary<string, object?>();
        await using (var command = new NpgsqlCommand(
            "select occurred_at, actor_member_id::text, client_ip, target_type, target_id, before_json::text, after_json::text, details_json::text "
            + "from audit_logs where action = @action", connection))
        {
            command.Parameters.AddWithValue("action", action);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), $"沒有 {action} 稽核紀錄");
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values[reader.GetName(i)] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
            }

            Assert.False(await reader.ReadAsync(), $"{action} 稽核紀錄超過 1 筆");
        }

        // 欄位一個都不能少寫，才算逐欄。
        Assert.Equal(values.Keys.Order(), expected.Keys.Order());
        foreach (var (column, text) in expected)
        {
            var want = await ResolveAsync(connection, text);
            var actual = values[column];
            if (want == "(無)")
            {
                Assert.True(actual is null, $"{column} 應為 null，實際 {actual}");
            }
            else if (column == "occurred_at")
            {
                // PostgreSQL 只存到微秒。
                Assert.Equal(testBase.TimeProvider.GetUtcNow().UtcDateTime, (DateTime)actual!, TimeSpan.FromMicroseconds(1));
            }
            else if (column.EndsWith("_json", StringComparison.Ordinal))
            {
                Assert.True(
                    actual is string json && JsonNode.DeepEquals(JsonNode.Parse(want), JsonNode.Parse(json)),
                    $"{column} 應為 {want}，實際 {actual}");
            }
            else
            {
                Assert.True(want == (string?)actual, $"{column} 應為 {want}，實際 {actual}");
            }
        }
    }

    private Exception? _lockError;
    private Exception? _auditError;

    // 合法流程都有交易，走 HTTP 觸發不到，所以直接呼叫。
    [When("在沒有交易的情況下取角色鎖與寫入稽核")]
    public async Task When無交易()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        this._lockError = await Record.ExceptionAsync(() => db.LockAdministratorRolesAsync(CancellationToken.None));
        this._auditError = await Record.ExceptionAsync(() => scope.ServiceProvider.GetRequiredService<IdentityApi.Security.SecurityAudit>()
            .WriteTargetAsync(db, Guid.NewGuid(), "x", "test.no_transaction", new { }, CancellationToken.None));
    }

    [Then("兩者都應被拒絕")]
    public void Then拒絕()
    {
        Assert.IsType<InvalidOperationException>(this._lockError);
        Assert.IsType<InvalidOperationException>(this._auditError);
    }

    // {會員:Email}、{應用:名稱}、{client:名稱} 換成資料庫裡的識別碼。
    private static async Task<string> ResolveAsync(NpgsqlConnection connection, string text)
    {
        foreach (Match match in Regex.Matches(text, @"\{(會員|應用|client):([^}]+)\}"))
        {
            var sql = match.Groups[1].Value switch
            {
                "會員" => "select id::text from members where email = @key",
                "應用" => "select id::text from developer_applications where name = @key",
                _ => "select client_id from developer_applications where name = @key",
            };
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("key", match.Groups[2].Value);
            text = text.Replace(match.Value, (string)(await command.ExecuteScalarAsync())!, StringComparison.Ordinal);
        }

        return text;
    }

    private Task OnRoleLockAsync(string body) => this.ExecuteAsync($"""
        create function pg_advisory_xact_lock(key integer) returns void language plpgsql as $$
        begin
          if key = hashtext('administrator-roles') then {body} end if;
          perform pg_catalog.pg_advisory_xact_lock(key::bigint);
        end $$;
        """);

    private Task ExecuteAsync(string sql) => FirstAdminSetupSteps.ExecuteAsync(this.ConnectionString, sql);
}
