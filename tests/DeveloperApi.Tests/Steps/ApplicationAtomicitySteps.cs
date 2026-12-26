using System.Data.Common;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ApplicationAtomicitySteps(DeveloperApiTestBase testBase)
{
    private readonly OAuthClientFaultInterceptor _fault = new();

    [Given("初始化可模擬 OAuth Client 資料庫錯誤的測試伺服器")]
    public void Given初始化可模擬資料庫錯誤的測試伺服器() =>
        testBase.Start(factory => factory.DbInterceptors.Add(this._fault));

    [Given("寫入 OAuth Client 時資料庫會失敗")]
    public void Given寫入OAuthClient失敗() => this._fault.Arm();

    [When("解除模擬的 OAuth Client 資料庫錯誤")]
    public void When解除錯誤() => this._fault.Disarm();

    [Then("模擬的 OAuth Client 資料庫錯誤應已發生")]
    public void Then錯誤已發生() => Assert.True(this._fault.Triggered, "沒有任何 OAuth Client 寫入指令符合攔截條件");

    [Then("回應的專案簡介應為 \"([^\"]*)\"")]
    public void Then專案簡介(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("description").GetString());

    [Then("回應的審核意見應為 \"([^\"]*)\"")]
    public void Then審核意見(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("reviewComment").GetString());

    private sealed class OAuthClientFaultInterceptor : DbCommandInterceptor
    {
        private bool _armed;

        public bool Triggered { get; private set; }

        public void Arm()
        {
            this._armed = true;
            this.Triggered = false;
        }

        public void Disarm() => this._armed = false;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.ThrowIfWritingOAuthClient(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            this.ThrowIfWritingOAuthClient(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfWritingOAuthClient(DbCommand command)
        {
            if (!this._armed)
            {
                return;
            }

            if (command.CommandText.Contains("INSERT INTO openiddict_applications", StringComparison.OrdinalIgnoreCase)
                || command.CommandText.Contains("UPDATE openiddict_applications", StringComparison.OrdinalIgnoreCase))
            {
                this.Triggered = true;
                throw new PostgresException("simulated oauth client write error", "ERROR", "ERROR", "40001");
            }
        }
    }
}
