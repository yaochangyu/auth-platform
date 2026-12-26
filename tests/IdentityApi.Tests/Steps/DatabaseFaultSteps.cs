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
    private string? _isolatedDatabase;
    private string? _isolatedConnectionString;

    private string ConnectionString => this._isolatedConnectionString ?? TestRunHooks.ConnectionString;

    [Given("^一個獨立的空資料庫$")]
    public async Task Given獨立資料庫()
    {
        this._isolatedDatabase = $"swallowed_{Guid.NewGuid():N}";
        this._isolatedConnectionString = await TestRunHooks.CreateIsolatedDatabaseAsync(this._isolatedDatabase);
    }

    [Given("^一個獨立的資料庫，內建 Client 已同步完成$")]
    public async Task Given已同步()
    {
        await this.Given獨立資料庫();
        await this.StartServerAsync();
        Assert.Null(this._startupError);
    }

    [AfterScenario]
    public async Task Drop獨立資料庫()
    {
        if (this._isolatedDatabase is { } database)
        {
            await TestRunHooks.DropIsolatedDatabaseAsync(database, this._isolatedConnectionString);
        }
    }

    [When("^伺服器以該獨立資料庫啟動$")]
    public Task When獨立啟動() => this.StartServerAsync();

    [When("^另一台伺服器以追加回呼網址 \"([^\"]*)\" 啟動$")]
    public Task When追加回呼網址(string uri) => this.StartServerAsync(new()
    {
        ["Auth:RequireHttps"] = "false",
        ["Auth:SeedRedirectUris:member-web-spa:0"] = uri,
    });

    [Given("^建立第一個內建 Client 之前，另一個實例搶先寫入 \"([^\"]*)\"$")]
    public void Given搶先寫入(string clientId) => this._fault.Arm("INSERT INTO openiddict_applications", () =>
    {
        this._fault.Disarm();
        using var connection = new NpgsqlConnection(this.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("INSERT INTO openiddict_applications (id, client_id) VALUES (gen_random_uuid()::text, @clientId)", connection);
        command.Parameters.AddWithValue("clientId", clientId);
        this._racedRows = command.ExecuteNonQuery();
    });

    [Then("^內建 Client \"([^\"]*)\" 的回呼網址不應包含 \"([^\"]*)\"$")]
    public async Task Then回呼網址不含(string clientId, string text) => Assert.DoesNotContain(text, await this.QueryAsync(
        "SELECT redirect_uris FROM openiddict_applications WHERE client_id = @value", clientId));

    [Then("^資料庫應有內建 Client \"([^\"]*)\"$")]
    public async Task Then應有Client(string clientIds) => Assert.Equal(
        string.Join('、', clientIds.Split('、').Order(StringComparer.Ordinal)),
        string.Join('、', (await this.QueryAsync("SELECT string_agg(client_id, '、') FROM openiddict_applications WHERE client_id = ANY(@value)", clientIds.Split('、')))
            .Split('、').Order(StringComparer.Ordinal)));

    // 兩個請求都走到寫入就一起放行；若修法讓後到者卡在資料列鎖而到不了這裡，逾時後放行先到者。
    [Given("^兩個確認請求盡量同時寫入（最多等 5 秒）$")]
    public void Given並行閘門()
    {
        var barrier = new Barrier(2);
        this._fault.Arm("UPDATE members", () => barrier.SignalAndWait(TimeSpan.FromSeconds(5)));
    }

    private async Task<string> QueryAsync(string sql, object value)
    {
        await using var connection = new NpgsqlConnection(this.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("value", value);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private async Task StartServerAsync(Dictionary<string, string>? settings = null)
    {
        await using var factory = new IdentityApiWebApplicationFactory(this.ConnectionString);
        factory.AuthDbInterceptors.Add(this._fault);
        foreach (var (key, value) in settings ?? [])
        {
            factory.Settings[key] = value;
        }

        this._startupError = Record.Exception(() => factory.CreateClient().Dispose());
    }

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

    // 插隊 SQL 的斷言放在這裡：在攔截器裡丟例外只會變成 500，與案例預期的 500 分不出來。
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
    public Task When另一台伺服器啟動() => this.StartServerAsync();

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
