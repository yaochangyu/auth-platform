using System.Data.Common;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.EntityFrameworkCore.Models;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ApplicationAtomicitySteps(DeveloperApiTestBase testBase)
{
    private readonly FaultState _fault = new();

    [Given("初始化可模擬 OAuth Client 資料庫錯誤的測試伺服器")]
    public void Given初始化可模擬資料庫錯誤的測試伺服器() =>
        testBase.Start(factory =>
        {
            factory.DbInterceptors.Add(new OAuthClientCommandFaultInterceptor(this._fault));
            factory.DbInterceptors.Add(new OAuthClientCommitFaultInterceptor(this._fault));
        });

    [Given("寫入 OAuth Client 時資料庫會在 \"([^\"]*)\" 失敗")]
    public void Given寫入OAuthClient失敗(string timing) => this._fault.Arm(timing switch
    {
        "寫入後" => FaultTiming.AfterWrite,
        "提交時" => FaultTiming.OnCommit,
        _ => throw new ArgumentOutOfRangeException(nameof(timing), timing, "未知的失敗時機"),
    });

    [When("解除模擬的 OAuth Client 資料庫錯誤")]
    public void When解除錯誤() => this._fault.Disarm();

    [Then("模擬的 OAuth Client 資料庫錯誤應已發生")]
    public void Then錯誤已發生() => Assert.True(this._fault.Triggered, "沒有任何 OAuth Client 寫入指令符合攔截條件");

    [Then("回應的專案簡介應為 \"([^\"]*)\"")]
    public void Then專案簡介(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("description").GetString());

    [Then("回應的審核意見應為 \"([^\"]*)\"")]
    public void Then審核意見(string expected) => Assert.Equal(expected, testBase.LastBody.GetProperty("reviewComment").GetString());

    [Then("不應存在顯示名稱為 \"([^\"]*)\" 的 OAuth Client")]
    public async Task Then不應存在OAuthClient(string displayName)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<OpenIddictStoreContext>();
        var exists = await store.Set<OpenIddictEntityFrameworkCoreApplication>()
            .AnyAsync(a => a.DisplayName == displayName);
        Assert.False(exists);
    }

    private enum FaultTiming
    {
        AfterWrite,
        OnCommit,
    }

    private sealed class FaultState
    {
        private bool _armed;
        private FaultTiming _timing;
        private DbTransaction? _targetTransaction;

        public bool Triggered { get; private set; }

        public void Arm(FaultTiming timing)
        {
            this._armed = true;
            this._timing = timing;
            this._targetTransaction = null;
            this.Triggered = false;
        }

        public void Disarm()
        {
            this._armed = false;
            this._targetTransaction = null;
        }

        public async ValueTask OnCommandExecutedAsync(DbCommand command, Func<ValueTask>? disposeResult = null)
        {
            if (!this._armed || !IsWritingOAuthClient(command))
            {
                return;
            }

            if (this._timing == FaultTiming.AfterWrite)
            {
                if (disposeResult is not null)
                {
                    await disposeResult();
                }

                this.Triggered = true;
                throw CreateFault();
            }

            this._targetTransaction = command.Transaction;
        }

        public void OnTransactionCommitting(DbTransaction transaction)
        {
            if (!this._armed || this._timing != FaultTiming.OnCommit || this._targetTransaction is null)
            {
                return;
            }

            if (ReferenceEquals(transaction, this._targetTransaction))
            {
                this.Triggered = true;
                throw CreateFault();
            }
        }

        private static bool IsWritingOAuthClient(DbCommand command) =>
            command.CommandText.Contains("INSERT INTO openiddict_applications", StringComparison.OrdinalIgnoreCase)
            || command.CommandText.Contains("UPDATE openiddict_applications", StringComparison.OrdinalIgnoreCase);

        private static PostgresException CreateFault() =>
            new("simulated oauth client write error", "ERROR", "ERROR", "40001");
    }

    private sealed class OAuthClientCommandFaultInterceptor(FaultState state) : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            await state.OnCommandExecutedAsync(command, result.DisposeAsync);
            return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            await state.OnCommandExecutedAsync(command);
            return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class OAuthClientCommitFaultInterceptor(FaultState state) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            state.OnTransactionCommitting(transaction);
            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }
    }
}
