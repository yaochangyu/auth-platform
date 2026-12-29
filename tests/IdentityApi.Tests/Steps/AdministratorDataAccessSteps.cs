using System.Collections.Concurrent;
using System.Data.Common;
using IdentityApi.Entities;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 交易、並行與查詢次數的保護（#213）。
[Binding]
public class AdministratorDataAccessSteps(PostgreSqlTestBase testBase, FirstAdminSetupSteps setup)
{
    private Member? _before;
    private NpgsqlConnection? _writer;

    [AfterScenario("administrator-management", Order = 0)]
    public async Task 放開資料列鎖()
    {
        if (this._writer is { } writer)
        {
            this._writer = null;
            await writer.DisposeAsync();
            NpgsqlConnection.ClearPool(writer);
        }
    }

    [Given("寄信佇列拒絕新增")]
    public Task Given寄信佇列拒絕新增() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, """
        create function reject_outbox() returns trigger language plpgsql as $$ begin raise exception 'outbox rejected'; end $$;
        create trigger reject_outbox before insert on outbox_messages for each row execute function reject_outbox();
        """);

    // integer 版本比內建的 bigint 版本更符合 hashtext 的回傳型別，只讓角色鎖失敗，其他鎖照常。
    [Given("取得管理員角色鎖會失敗")]
    public Task Given角色鎖失敗() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, """
        create function pg_advisory_xact_lock(key integer) returns void language plpgsql as $$
        begin
          if key = hashtext('administrator-roles') then raise exception 'lock rejected'; end if;
          perform pg_catalog.pg_advisory_xact_lock(key::bigint);
        end $$;
        """);

    [Given("^記下會員 \"([^\"]*)\" 的現況並給予 (\\d+) 個有效 Session$")]
    [When("^記下會員 \"([^\"]*)\" 的現況並給予 (\\d+) 個有效 Session$")]
    public async Task Given記下現況(string email, int count)
    {
        this._before = await setup.MemberAsync(email);
        var now = testBase.TimeProvider.GetUtcNow();
        await using var db = setup.Db();
        for (var i = 0; i < count; i++)
        {
            db.Sessions.Add(new Session { Id = Guid.NewGuid(), MemberId = this._before.Id, CreatedAt = now, LastSeenAt = now });
        }

        await db.SaveChangesAsync();
        // 讓「更新時間未變」看得出差別：異動若留下來，UpdatedAt 會是推進後的時間。
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(1));
    }

    [Then("會員 \"([^\"]*)\" 的角色、SecurityStamp、更新時間與 Session 應維持原狀")]
    public async Task Then維持原狀(string email)
    {
        var after = await setup.MemberAsync(email);
        Assert.Equal(this._before!.Role, after.Role);
        Assert.Equal(this._before.SecurityStamp, after.SecurityStamp);
        Assert.Equal(this._before.UpdatedAt, after.UpdatedAt);
        await using var db = setup.Db();
        var sessions = await db.Sessions.Where(session => session.MemberId == after.Id).ToListAsync();
        Assert.True(sessions.Count >= 2);
        Assert.All(sessions, session => Assert.Null(session.RevokedAt));
    }

    [Then("寄信佇列應為空")]
    public Task Then佇列為空() => this.Then佇列筆數(0);

    [Then("^寄信佇列應有 (\\d+) 筆$")]
    public async Task Then佇列筆數(int count)
    {
        await using var db = setup.Db();
        Assert.Equal(count, await db.OutboxMessages.CountAsync());
    }

    [Then("應有 1 筆稽核寫入失敗的錯誤日誌，對象 \"([^\"]*)\"、動作 \"([^\"]*)\"")]
    public async Task Then錯誤日誌(string email, string action)
    {
        var id = (await setup.MemberAsync(email)).Id;
        var log = Assert.Single(testBase.Factory.Logs, entry => entry.Message.StartsWith("管理員角色異動稽核紀錄寫入失敗", StringComparison.Ordinal));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, log.Level);
        Assert.NotNull(log.Exception);
        Assert.Contains(log.Properties, p => p.Key == "MemberId" && Equals(p.Value, id));
        Assert.Contains(log.Properties, p => p.Key == "Action" && Equals(p.Value, action));
    }

    [Given("另一條連線正在把 \"([^\"]*)\" 的顯示名稱改為 \"([^\"]*)\"")]
    public async Task Given併行改名(string email, string name)
    {
        this._writer = new NpgsqlConnection(setup.ConnectionString);
        await this._writer.OpenAsync();
        await using var command = new NpgsqlCommand("begin; update members set display_name = @name where email = @email", this._writer);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("email", email);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    [When("等到請求卡在資料列鎖後提交另一條連線")]
    public async Task When提交另一條連線()
    {
        // 資料列鎖的等待在 pg_locks 是「等對方的交易結束」。
        const string sql = "select count(*) from pg_stat_activity where datname = current_database() and wait_event = 'transactionid'";
        await using (var observer = new NpgsqlConnection(setup.ConnectionString))
        {
            await observer.OpenAsync();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                await using var query = new NpgsqlCommand(sql, observer);
                if ((long)(await query.ExecuteScalarAsync())! == 1)
                {
                    break;
                }

                Assert.True(DateTime.UtcNow < deadline, "請求沒有卡在資料列鎖");
                await Task.Delay(50);
            }
        }

        await using var commit = new NpgsqlCommand("commit", this._writer);
        await commit.ExecuteNonQueryAsync();
        await testBase.RecordAsync(await setup.Pending.Single());
    }

    [Then("會員 \"([^\"]*)\" 的顯示名稱應為 \"([^\"]*)\"")]
    public async Task Then顯示名稱(string email, string name) => Assert.Equal(name, (await setup.MemberAsync(email)).DisplayName);

    [Given("^會員 \"([^\"]*)\" 的建立時間提早 (\\d+) 天$")]
    public async Task Given提早建立(string email, int days)
    {
        await using var db = setup.Db();
        Assert.Equal(1, await db.Database.ExecuteSqlAsync(
            $"update members set created_at = created_at - make_interval(days => {days}) where email = {email}"));
    }

    [Given("開始計算資料庫指令")]
    [When("開始計算資料庫指令")]
    public void Given開始計算() => setup.Commands.Clear();

    [Then("^資料庫指令數不超過 (\\d+)$")]
    public void Then指令數(int max)
    {
        var commands = setup.Commands.Commands.ToArray();
        Assert.True(commands.Length is > 0 && commands.Length <= max,
            $"資料庫指令 {commands.Length} 個（上限 {max}）：\n{string.Join("\n---\n", commands)}");
    }

    // 明寫 CancellationToken.None 時編譯器與 CA2016 都不會擋，只能在指令執行時檢查。
    [Then("每個資料庫指令都可隨請求取消")]
    public void Then可取消()
    {
        var commands = setup.Commands.Uncancellable.ToArray();
        Assert.True(commands.Length == 0, $"沒有傳取消權杖的指令：\n{string.Join("\n---\n", commands)}");
    }

    [Then("會員 \"([^\"]*)\" 的更新時間應已更新")]
    // PostgreSQL 只存到微秒，故容許 1 微秒誤差。
    public async Task Then更新時間已更新(string email) => Assert.Equal(
        testBase.TimeProvider.GetUtcNow(), (await setup.MemberAsync(email)).UpdatedAt!.Value, TimeSpan.FromMicroseconds(1));

    // 只掛在受測主機的 IdentityApiDbContext；測試自己查資料的連線不經過這裡。
    internal sealed class CommandCounter : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Commands { get; } = new();

        public ConcurrentQueue<string> Uncancellable { get; } = new();

        public void Clear()
        {
            this.Commands.Clear();
            this.Uncancellable.Clear();
        }

        private void Record(DbCommand command, CancellationToken cancellationToken)
        {
            this.Commands.Enqueue(command.CommandText);
            if (!cancellationToken.CanBeCanceled)
            {
                this.Uncancellable.Enqueue(command.CommandText);
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.Record(command, cancellationToken);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            this.Record(command, cancellationToken);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            this.Record(command, cancellationToken);
            return ValueTask.FromResult(result);
        }
    }
}
