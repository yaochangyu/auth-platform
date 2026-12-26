using System.Data.Common;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class DatabaseFaultSteps(PostgreSqlTestBase testBase)
{
    private readonly FaultInterceptor _fault = new();
    private int _racedRows;
    private Exception? _startupError;

    [Given("^初始化可模擬資料庫錯誤的測試伺服器$")]
    public Task Given初始化() => testBase.StartAsync(factory => factory.DbInterceptors.Add(this._fault));

    [Given("^初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"$")]
    public Task Given初始化並啟用提供者(string provider) => testBase.StartAsync(factory =>
    {
        factory.SocialProviders.Add(provider);
        factory.DbInterceptors.Add(this._fault);
    });

    [Given("^之後執行 \"([^\"]*)\" 時資料庫回報錯誤碼 \"([^\"]*)\"$")]
    public void Given之後寫入失敗(string sql, string sqlState) => this._fault.Arm(sql, () =>
        throw new PostgresException("simulated database error", "ERROR", "ERROR", sqlState));

    [Given("^清除 \"([^\"]*)\" 的 Email 驗證碼之前，另一個請求搶先用掉變更權杖並刪掉該驗證碼$")]
    public void Given另一個請求搶先確認(string email) => this._fault.Arm("DELETE FROM email_otps", () => this.Execute(
        """
        UPDATE verification_tokens SET used_at = now() WHERE used_at IS NULL AND member_id = (SELECT id FROM members WHERE email LIKE @email);
        DELETE FROM email_otps WHERE member_id = (SELECT id FROM members WHERE email LIKE @email);
        """,
        email));

    [Given("^清除 \"([^\"]*)\" 的 Email 驗證碼之前，清除 Worker 搶先刪掉該驗證碼$")]
    public void GivenWorker搶先刪除(string email) => this._fault.Arm("DELETE FROM email_otps", () => this.Execute(
        "DELETE FROM email_otps WHERE member_id = (SELECT id FROM members WHERE email LIKE @email)", email));

    [When("^解除模擬的資料庫錯誤$")]
    public void When解除() => this._fault.Disarm();

    [Then("^模擬的資料庫錯誤應已發生$")]
    public void Then錯誤已發生() => Assert.True(this._fault.Triggered, "沒有任何指令符合攔截條件");

    // 插隊 SQL 的斷言放在這裡：在攔截器裡丟例外會被 catch (DbUpdateException) 吞掉而看不出來。
    [Then("^模擬的插隊應已改到 (\\d+) 筆資料$")]
    public void Then插隊已發生(int rows) => Assert.Equal(rows, this._racedRows);

    // 用另一條連線改資料，模擬在 SaveChanges 送出前插隊的並行請求。
    private void Execute(string sql, string email)
    {
        using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        // 既有建立會員步驟會在 Email 的 @ 前加情境後綴。
        command.Parameters.AddWithValue("email", email.Replace("@", "-%@", StringComparison.Ordinal));
        this._racedRows = command.ExecuteNonQuery();
    }

    [When("^另一台伺服器啟動並同步內建 Client$")]
    public async Task When另一台伺服器啟動()
    {
        await using var factory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString);
        factory.AuthDbInterceptors.Add(this._fault);
        this._startupError = Record.Exception(() => factory.CreateClient().Dispose());
    }

    [Then("^該伺服器應啟動失敗$")]
    public void Then啟動失敗() => Assert.NotNull(this._startupError);

    [Then("^該伺服器應啟動成功$")]
    public void Then啟動成功() => Assert.Null(this._startupError);

    private sealed class FaultInterceptor : DbCommandInterceptor
    {
        private string? _sql;
        private Action? _action;

        public bool Triggered { get; private set; }

        public void Arm(string sql, Action action) => (this._sql, this._action) = (sql, action);

        public void Disarm() => this._sql = null;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.RunIfMatched(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            this.RunIfMatched(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void RunIfMatched(DbCommand command)
        {
            if (this._sql is { } sql && command.CommandText.Contains(sql, StringComparison.OrdinalIgnoreCase))
            {
                this.Triggered = true;
                this._action!();
            }
        }
    }
}
