using System.Data.Common;
using System.Net;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class DatabaseFaultSteps(PostgreSqlTestBase testBase)
{
    private readonly FaultInterceptor _fault = new();

    [Given("^初始化可模擬資料庫錯誤的測試伺服器$")]
    public Task Given初始化() => testBase.StartAsync(factory => factory.DbInterceptors.Add(this._fault));

    [Given("^初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 \"([^\"]*)\"$")]
    public Task Given初始化並啟用提供者(string provider) => testBase.StartAsync(factory =>
    {
        factory.SocialProviders.Add(provider);
        factory.DbInterceptors.Add(this._fault);
    });

    [Given("^之後執行 \"([^\"]*)\" 時資料庫回報權限不足$")]
    public void Given之後寫入失敗(string sql) => this._fault.Sql = sql;

    [Then("^模擬的資料庫錯誤應已發生$")]
    public void Then錯誤已發生() => Assert.True(this._fault.Triggered, $"沒有任何指令符合 {this._fault.Sql}");

    [Then("^應回報系統錯誤：狀態碼 500，或導向帶有 code 為 \"([^\"]*)\"$")]
    public void Then回報系統錯誤(string code)
    {
        var response = testBase.LastResponse!;
        var location = response.Headers.Location?.ToString() ?? string.Empty;
        Assert.True(
            response.StatusCode == HttpStatusCode.InternalServerError || location.Contains($"code={code}", StringComparison.Ordinal),
            $"實際：{(int)response.StatusCode} {location}");
    }

    private sealed class FaultInterceptor : DbCommandInterceptor
    {
        public string? Sql { get; set; }

        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.ThrowIfMatched(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            this.ThrowIfMatched(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfMatched(DbCommand command)
        {
            if (this.Sql is { } sql && command.CommandText.Contains(sql, StringComparison.OrdinalIgnoreCase))
            {
                this.Triggered = true;
                throw new PostgresException("permission denied for table", "ERROR", "ERROR", "42501");
            }
        }
    }
}
