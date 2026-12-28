using System.Data.Common;
using AuthShared;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class ActiveMemberCountSteps(DeveloperApiTestBase testBase)
{
    private readonly Dictionary<string, string> _memberSubjects = [];
    private SqlCounterInterceptor? _sqlCounter;

    [Given("開始統計 OpenIddict 授權 SQL 查詢次數")]
    public async Task Given開始統計Sql查詢()
    {
        this._sqlCounter = new SqlCounterInterceptor();
        await testBase.StopAsync();
        testBase.Start(factory => factory.DbInterceptors.Add(this._sqlCounter));
    }

    [Given("專案 \"([^\"]*)\" 已被管理員斷路停用")]
    public async Task Given專案被斷路停用(string projectName)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeveloperApiDbContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        var appId = testBase.ApplicationIds[projectName];
        var clientId = testBase.ClientIds[projectName];
        var now = testBase.Factory.TimeProvider.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Applications.Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApplicationStatus.Suspended));
        await ApplicationCircuitBreaker.TripAsync(db, clients, authorizations, tokens, appId, clientId, now, CancellationToken.None);
        await tx.CommitAsync();
    }

    [Then("查詢 openiddict_authorizations 資料表的 SQL 次數應為 (\\d+)")]
    public void ThenSql查詢次數(int expected)
    {
        Assert.NotNull(this._sqlCounter);
        Assert.Equal(expected, this._sqlCounter.OpenIddictAuthorizationQueryCount);
    }

    private sealed class SqlCounterInterceptor : DbCommandInterceptor
    {
        private int _count;

        public int OpenIddictAuthorizationQueryCount => Volatile.Read(ref this._count);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            CountIfAuthorizationQuery(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            CountIfAuthorizationQuery(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void CountIfAuthorizationQuery(string sql)
        {
            if (sql.Contains("openiddict_authorizations", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref this._count);
            }
        }
    }

    [Given("會員 \"([^\"]*)\" 對專案 \"([^\"]*)\" 有 (\\d+) 筆(有效永久|已撤銷永久|有效臨時)授權")]
    public async Task Given會員授權(string memberName, string projectName, int count, string kind)
    {
        if (!this._memberSubjects.TryGetValue(memberName, out var subject))
        {
            this._memberSubjects[memberName] = subject = Guid.NewGuid().ToString();
        }

        var (status, type) = kind switch
        {
            "有效永久" => (Statuses.Valid, AuthorizationTypes.Permanent),
            "已撤銷永久" => (Statuses.Revoked, AuthorizationTypes.Permanent),
            "有效臨時" => (Statuses.Valid, AuthorizationTypes.AdHoc),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知授權類型"),
        };

        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();

        var app = await applications.FindByClientIdAsync(testBase.ClientIds[projectName])
                  ?? throw new InvalidOperationException($"找不到 ClientId：{projectName}");
        var appId = await applications.GetIdAsync(app);

        for (var i = 0; i < count; i++)
        {
            var descriptor = new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                Subject = subject,
                Status = status,
                Type = type,
            };
            descriptor.Scopes.UnionWith(["openid", "profile"]);
            await authorizations.CreateAsync(descriptor);
        }
    }

    [When("開發者 \"([^\"]*)\" 取得自己的專案清單")]
    public Task When取得專案清單(string developer) =>
        testBase.SendAsync(HttpMethod.Get, "/api/v1/applications", testBase.TokenFor(developer));

    [Then("回應的授權會員數應為 (\\d+)")]
    public void Then回應授權會員數(int expected)
    {
        Assert.True(
            testBase.LastBody.TryGetProperty("activeMemberCount", out var prop),
            $"回應缺少 activeMemberCount 欄位：{testBase.LastBodyText}");
        Assert.Equal(expected, prop.GetInt32());
    }

    [Then("清單中專案 \"([^\"]*)\" 的授權會員數應為 (\\d+)")]
    public void Then清單中授權會員數(string projectName, int expected)
    {
        var items = testBase.LastBody.GetProperty("items").EnumerateArray();
        var item = items.Single(x => x.GetProperty("name").GetString() == projectName);
        Assert.True(
            item.TryGetProperty("activeMemberCount", out var prop),
            $"清單項目缺少 activeMemberCount 欄位：{item}");
        Assert.Equal(expected, prop.GetInt32());
    }
}
