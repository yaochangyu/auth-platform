using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AuthShared;
using AuthShared.ClientSecrets;
using DeveloperApi.Infrastructure;
using DeveloperApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeveloperApi.Tests.Steps;

[Binding]
public sealed class ApplicationRowLockSteps(DeveloperApiTestBase testBase) : IAsyncDisposable
{
    private readonly NonTxReadGateState _readGate = new();
    private readonly NonTxReadGateState _clientReadGate = new();
    private NpgsqlConnection? _lockConn;
    private NpgsqlTransaction? _lockTx;
    private int _lockBackendPid;
    private Task<HttpResponseMessage>? _pendingRequest;
    private Task<HttpResponseMessage>? _secondPendingRequest;
    private int[]? _overlapStatusCodes;

    [Given("初始化可攔截應用專案交易外讀取的測試伺服器")]
    public void Given初始化可攔截讀取伺服器() =>
        testBase.Start(factory => factory.DbInterceptors.Add(new NonTxAppReadInterceptor(this._readGate, this._clientReadGate)));

    [Given("已啟用 Client 讀取閘門")]
    public void Given已啟用Client讀取閘門() => this._clientReadGate.Arm();

    [Given("外部交易已先鎖定專案 \"([^\"]*)\"")]
    public async Task Given外部交易鎖定專案(string project)
    {
        this._lockConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await this._lockConn.OpenAsync();
        this._lockBackendPid = this._lockConn.ProcessID;
        this._lockTx = await this._lockConn.BeginTransactionAsync();

        // 與 admin-api、developer-api 一致的鎖列起點：先以 FOR UPDATE 鎖住應用專案列。
        await using var cmd = new NpgsqlCommand("select 1 from developer_applications where id = @id for update", this._lockConn, this._lockTx);
        cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project]);
        await cmd.ExecuteScalarAsync();
    }

    [When("開發者 \"([^\"]*)\" 非同步將專案 \"([^\"]*)\" 修改為名稱 \"([^\"]*)\"、用途 \"([^\"]*)\" 並重新送出審核")]
    public void When非同步重新送審(string developer, string project, string newName, string newPurpose)
    {
        this._readGate.Arm();
        this._pendingRequest = this.SendPendingAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/resubmit",
            testBase.TokenFor(developer),
            new
            {
                name = newName,
                description = "補充後的簡介",
                contactEmail = "dev@example.com",
                logoUrl = (string?)null,
                homepageUrl = (string?)null,
                purpose = newPurpose,
                organizationName = "重送團隊",
                oauthClient = new
                {
                    clientType = "Confidential",
                    redirectUris = new[] { "https://app.example.com/v2/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid", "profile", "email" },
                },
            });
    }

    [When("開發者 \"([^\"]*)\" 非同步將專案 \"([^\"]*)\" 更新為名稱 \"([^\"]*)\"")]
    public void When非同步更新專案(string developer, string project, string newName)
    {
        this._readGate.Arm();
        this._pendingRequest = this.SendPendingAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}",
            testBase.TokenFor(developer),
            new
            {
                name = newName,
                description = "更新後的簡介",
                contactEmail = "dev@example.com",
                logoUrl = (string?)null,
                homepageUrl = (string?)null,
                purpose = "更新後的業務說明",
                organizationName = (string?)null,
            });
    }

    [When("開發者 \"([^\"]*)\" 非同步設定專案 \"([^\"]*)\" 的 OAuth Client：類型 \"([^\"]*)\"、Redirect URIs \"([^\"]*)\"、Post Logout URIs \"([^\"]*)\"、範疇 \"([^\"]*)\"")]
    public void When非同步設定OAuthClient(string developer, string project, string type, string redirectUris, string postLogoutUris, string scopes)
    {
        this._readGate.Arm();
        this._pendingRequest = this.SendPendingAsync(
            HttpMethod.Put,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client",
            testBase.TokenFor(developer),
            new
            {
                clientType = type,
                redirectUris = Split(redirectUris),
                postLogoutRedirectUris = Split(postLogoutUris),
                scopes = Split(scopes),
            });
    }

    [When("開發者 \"([^\"]*)\" 同時送出兩次專案 \"([^\"]*)\" 的重新送審，兩者都讀取狀態或等待列鎖後放行")]
    public async Task When同時送出兩次重新送審(string developer, string project)
    {
        this.When非同步重新送審(developer, project, "第一次", "用途一");
        var first = this._pendingRequest!;
        await this.WaitForReadGateOrDbLockAsync();

        this._secondPendingRequest = this.SendPendingAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/resubmit",
            testBase.TokenFor(developer),
            new
            {
                name = "第二次",
                description = "d",
                contactEmail = "dev@example.com",
                logoUrl = (string?)null,
                homepageUrl = (string?)null,
                purpose = "用途二",
                organizationName = "t",
                oauthClient = new
                {
                    clientType = "Confidential",
                    redirectUris = new[] { "https://app.example.com/v2/callback" },
                    postLogoutRedirectUris = Array.Empty<string>(),
                    scopes = new[] { "openid" },
                },
            });

        await using var probe = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probe.OpenAsync();
        var expectedWaitingCount = this._readGate.EnteredTask.IsCompleted ? 1L : 2L;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            await using var cmd = new NpgsqlCommand(
                """
                with recursive w(pid) as (
                    select pid from pg_stat_activity where @p = any(pg_blocking_pids(pid))
                    union
                    select a.pid from pg_stat_activity a join w on w.pid = any(pg_blocking_pids(a.pid)))
                select count(*) from w
                """,
                probe);
            cmd.Parameters.AddWithValue("p", this._lockBackendPid);
            if ((long)(await cmd.ExecuteScalarAsync())! >= expectedWaitingCount)
            {
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, "等待第二個請求逾時");
            await Task.Delay(25);
        }

        await this._lockTx!.CommitAsync();
        await this._lockTx.DisposeAsync();
        this._lockTx = null;

        if (expectedWaitingCount == 1L)
        {
            await this._secondPendingRequest;
        }

        this._readGate.Release();
        await Task.WhenAll(first, this._secondPendingRequest);
        this._overlapStatusCodes = [.. new[] { (int)first.Result.StatusCode, (int)this._secondPendingRequest.Result.StatusCode }.Order()];
    }

    [When("開發者 \"([^\"]*)\" 非同步為專案 \"([^\"]*)\" 產生 Client Secret")]
    public void When非同步產生Secret(string developer, string project)
    {
        this._readGate.Arm();
        this._pendingRequest = this.SendPendingAsync(
            HttpMethod.Post,
            $"/api/v1/applications/{testBase.ApplicationIds[project]}/oauth-client/secrets",
            testBase.TokenFor(developer));
    }

    [When("等待該請求讀取狀態或等待列鎖後，在外部交易將專案 \"([^\"]*)\" 停用並放行")]
    public async Task When等待後停用並放行(string project)
    {
        await this.WaitForReadGateOrDbLockAsync();
        await this.SimulateAdminSuspendInLockTxAsync(project);
        await this.CommitReleaseAndCaptureAsync();
    }

    [When("等待該請求讀取 Client 後由另一連線更新專案 \"([^\"]*)\" 的 Client 並行權杖並放行")]
    public async Task When等待讀取Client後更新並行權杖並放行(string project)
    {
        await this._clientReadGate.EnteredTask.WaitAsync(TimeSpan.FromSeconds(10));

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update openiddict_applications set concurrency_token = @token where client_id = @clientId",
            conn);
        cmd.Parameters.AddWithValue("token", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("clientId", testBase.ClientIds[project]);
        await cmd.ExecuteNonQueryAsync();

        this._readGate.Release();
        this._clientReadGate.Release();

        var response = await this._pendingRequest!;
        testBase.LastResponse = response;
        testBase.SetLastBody(await response.Content.ReadAsStringAsync());
    }

    [Then("兩個重疊請求應一個回傳 200、另一個回傳 409")]
    public void Then重疊請求應一成功一衝突() => Assert.Equal([200, 409], this._overlapStatusCodes!);

    [Then("專案 \"([^\"]*)\" 的應用列應可立即以 FOR UPDATE NOWAIT 上鎖")]
    public async Task Then應用列可立即上鎖(string project)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(
            "select 1 from developer_applications where id = @id for update nowait",
            conn,
            tx);
        cmd.Parameters.AddWithValue("id", testBase.ApplicationIds[project]);
        var result = await cmd.ExecuteScalarAsync();
        Assert.NotNull(result);
        await tx.RollbackAsync();
    }

    [When("等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 \"([^\"]*)\" 為名稱 \"([^\"]*)\"、用途 \"([^\"]*)\" 並放行")]
    public async Task When等待後重新送審並放行(string project, string newName, string newPurpose)
    {
        await this.WaitForReadGateOrDbLockAsync();
        await this.SimulateDeveloperResubmitInLockTxAsync(project, newName, newPurpose);
        await this.CommitReleaseAndCaptureAsync();
    }

    [When("等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 \"([^\"]*)\" 為名稱 \"([^\"]*)\" 並由管理員核准後放行")]
    public async Task When等待後重送並核准後放行(string project, string newName)
    {
        await this.WaitForReadGateOrDbLockAsync();
        await this.SimulateDeveloperResubmitInLockTxAsync(project, newName, "已補充完整服務流程");
        await this.SimulateAdminApproveInLockTxAsync(project);
        await this.CommitReleaseAndCaptureAsync();
    }

    [Then("Auth Server 中專案 \"([^\"]*)\" 的 Client 不應標記為待審核")]
    public async Task ThenClient不應標記為待審核(string project)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var client = (await applications.FindByClientIdAsync(testBase.ClientIds[project]))!;
        var properties = await applications.GetPropertiesAsync(client);
        var isPending = properties.TryGetValue(ClientProperties.PendingApproval, out var value)
            && value.ValueKind == JsonValueKind.True;
        Assert.False(isPending, "OAuth Client 不應標記為待審核");
    }

    [Then("回應的 Problem Details 應包含訊息 \"([^\"]*)\"")]
    public void ThenProblemDetails包含訊息(string expected)
    {
        var title = testBase.LastBody.GetProperty("title").GetString();
        Assert.Contains(expected, title);
    }

    private Task<HttpResponseMessage> SendPendingAsync(HttpMethod method, string url, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return testBase.Client.SendAsync(request);
    }

    private async Task WaitForReadGateOrDbLockAsync()
    {
        await using var probeConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await probeConn.OpenAsync();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (this._readGate.EnteredTask.IsCompleted)
            {
                return;
            }

            await using var cmd = new NpgsqlCommand(
                "select exists(select 1 from pg_stat_activity where @lockPid = any(pg_blocking_pids(pid)))",
                probeConn);
            cmd.Parameters.AddWithValue("lockPid", this._lockBackendPid);
            if ((bool)(await cmd.ExecuteScalarAsync())!)
            {
                return;
            }

            if (this._pendingRequest!.IsCompleted)
            {
                Assert.Fail("非同步請求既未進入交易外讀取閘門，也未等待應用專案列鎖即已完成。");
            }

            await Task.Delay(25);
        }

        Assert.Fail("等待請求進入讀取閘門或等待應用專案列鎖逾時。");
    }

    // 依 admin-api ApplicationStatusService 相同的寫入順序與內容模擬核准（於已鎖住應用列的交易內執行）：
    // 先更新 OpenIddict Client（移除 pending_approval 與 suspended），再更新 developer_applications 為 Active。
    private async Task SimulateAdminApproveInLockTxAsync(string project)
    {
        var appId = testBase.ApplicationIds[project];
        var clientId = testBase.ClientIds[project];
        var now = testBase.Factory.TimeProvider.GetUtcNow();

        await this.InLockOpenIddictTransactionAsync(async clients =>
        {
            if (await clients.FindByClientIdAsync(clientId) is { } client)
            {
                await ApplicationCircuitBreaker.UpdateClientPropertiesAsync(
                    clients, client, pendingApproval: false, suspended: false, CancellationToken.None);
            }
        });

        await using var cmd = new NpgsqlCommand(
            """
            update developer_applications
            set status = @status, review_comment = null, reviewed_at = @now, updated_at = @now
            where id = @id
            """,
            this._lockConn,
            this._lockTx);
        cmd.Parameters.AddWithValue("id", appId);
        cmd.Parameters.AddWithValue("status", (int)ApplicationStatus.Active);
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task SimulateAdminSuspendInLockTxAsync(string project)
    {
        var appId = testBase.ApplicationIds[project];
        var clientId = testBase.ClientIds[project];
        var now = testBase.Factory.TimeProvider.GetUtcNow();

        await this.InLockOpenIddictTransactionAsync(async clients =>
        {
            if (await clients.FindByClientIdAsync(clientId) is { } client)
            {
                await ApplicationCircuitBreaker.UpdateClientPropertiesAsync(
                    clients, client, pendingApproval: false, suspended: true, CancellationToken.None);
            }
        });

        await using var cmd = new NpgsqlCommand(
            """
            update developer_applications
            set status = @status, review_comment = @reason, reviewed_at = @now, updated_at = @now
            where id = @id
            """,
            this._lockConn,
            this._lockTx);
        cmd.Parameters.AddWithValue("id", appId);
        cmd.Parameters.AddWithValue("status", (int)ApplicationStatus.Suspended);
        cmd.Parameters.AddWithValue("reason", "管理員停用");
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync();
    }

    // 依 developer-api ApplicationsController.Resubmit 相同的寫入順序與內容模擬重新送審（於已鎖住應用列的交易內執行）：
    // 先更新 developer_applications 為 PendingReview，再更新 OpenIddict Client（含 pending_approval = true）。
    private async Task SimulateDeveloperResubmitInLockTxAsync(string project, string newName, string newPurpose)
    {
        var appId = testBase.ApplicationIds[project];
        var clientId = testBase.ClientIds[project];
        var now = testBase.Factory.TimeProvider.GetUtcNow();

        await using var cmd = new NpgsqlCommand(
            """
            update developer_applications
            set name = @name,
                description = @description,
                purpose = @purpose,
                organization_name = @org,
                status = @status,
                review_comment = null,
                updated_at = @now
            where id = @id
            """,
            this._lockConn,
            this._lockTx);
        cmd.Parameters.AddWithValue("id", appId);
        cmd.Parameters.AddWithValue("name", newName);
        cmd.Parameters.AddWithValue("description", "補充後的簡介");
        cmd.Parameters.AddWithValue("purpose", newPurpose);
        cmd.Parameters.AddWithValue("org", "重送團隊");
        cmd.Parameters.AddWithValue("status", (int)ApplicationStatus.PendingReview);
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync();

        await this.InLockOpenIddictTransactionAsync(async clients =>
        {
            if (await clients.FindByClientIdAsync(clientId) is { } client)
            {
                var descriptor = new OpenIddictApplicationDescriptor();
                await clients.PopulateAsync(descriptor, client);
                descriptor.Properties[ClientProperties.PendingApproval] = JsonSerializer.SerializeToElement(true);
                descriptor.DisplayName = newName;
                descriptor.ConsentType = ConsentTypes.Explicit;
                descriptor.ClientType = ClientTypes.Confidential;
                descriptor.RedirectUris.Clear();
                descriptor.RedirectUris.Add(new Uri("https://app.example.com/v2/callback"));
                descriptor.PostLogoutRedirectUris.Clear();
                descriptor.Permissions.Clear();
                descriptor.Permissions.UnionWith([
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.Endpoints.Revocation,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.ResponseTypes.Code,
                    Permissions.GrantTypes.ClientCredentials,
                    Permissions.Prefixes.Scope + Scopes.OpenId,
                    Permissions.Prefixes.Scope + Scopes.Profile,
                    Permissions.Prefixes.Scope + Scopes.Email,
                ]);
                descriptor.Requirements.Clear();
                descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
                descriptor.ClientSecret ??= Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                descriptor.Properties.TryAdd(ClientSecretSet.PropertyName, ClientSecretSet.Empty.ToJson());
                await clients.UpdateAsync(client, descriptor);
            }
        });
    }

    private async Task InLockOpenIddictTransactionAsync(Func<IOpenIddictApplicationManager, Task> action)
    {
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var openIddictContext = scope.ServiceProvider.GetRequiredService<OpenIddictStoreContext>();
        var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        var connectionString = openIddictContext.Database.GetConnectionString();
        openIddictContext.Database.SetDbConnection(this._lockConn);
        try
        {
            await openIddictContext.Database.UseTransactionAsync(this._lockTx);
            await action(clients);
        }
        finally
        {
            await openIddictContext.Database.UseTransactionAsync(null);
            openIddictContext.Database.SetDbConnection(null);
            openIddictContext.Database.SetConnectionString(connectionString);
        }
    }

    private async Task CommitReleaseAndCaptureAsync()
    {
        await this._lockTx!.CommitAsync();
        await this._lockTx.DisposeAsync();
        this._lockTx = null;

        this._readGate.Release();

        var response = await this._pendingRequest!;
        testBase.LastResponse = response;
        testBase.SetLastBody(await response.Content.ReadAsStringAsync());
    }

    private static string[] Split(string value) =>
        value.Length == 0 ? [] : value.Split('、', StringSplitOptions.RemoveEmptyEntries);

    public async ValueTask DisposeAsync()
    {
        this._readGate.Release();
        this._clientReadGate.Release();

        if (this._pendingRequest is { IsCompleted: false })
        {
            try
            {
                await this._pendingRequest.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 忽略清理階段的請求例外
            }
        }

        if (this._secondPendingRequest is { IsCompleted: false })
        {
            try
            {
                await this._secondPendingRequest.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 忽略清理階段的請求例外
            }
        }

        if (this._lockTx is not null)
        {
            await this._lockTx.DisposeAsync();
        }

        if (this._lockConn is not null)
        {
            await this._lockConn.DisposeAsync();
        }
    }

    private sealed class NonTxReadGateState
    {
        private readonly object _sync = new();
        private bool _armed;
        private TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task EnteredTask => this._entered.Task;

        public void Arm()
        {
            lock (this._sync)
            {
                this._armed = true;
                this._entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                this._released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void Release()
        {
            lock (this._sync)
            {
                this._armed = false;
                this._released.TrySetResult();
            }
        }

        public async Task WaitIfArmedAsync(CancellationToken cancellationToken)
        {
            Task releaseTask;
            lock (this._sync)
            {
                if (!this._armed)
                {
                    return;
                }

                this._armed = false;
                this._entered.TrySetResult();
                releaseTask = this._released.Task;
            }

            await releaseTask.WaitAsync(cancellationToken);
        }
    }

    private sealed class NonTxAppReadInterceptor(NonTxReadGateState appReadGate, NonTxReadGateState clientReadGate) : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (IsNonTransactionalAppRead(command))
            {
                await appReadGate.WaitIfArmedAsync(cancellationToken);
            }
            else if (IsOpenIddictApplicationRead(command))
            {
                await clientReadGate.WaitIfArmedAsync(cancellationToken);
            }

            return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        private static bool IsNonTransactionalAppRead(DbCommand command) =>
            command.Transaction is null
            && command.CommandText.Contains("FROM developer_applications", StringComparison.OrdinalIgnoreCase)
            && !command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)
            && !command.CommandText.Contains("FOR SHARE", StringComparison.OrdinalIgnoreCase);

        private static bool IsOpenIddictApplicationRead(DbCommand command) =>
            command.CommandText.Contains("FROM openiddict_applications", StringComparison.OrdinalIgnoreCase);
    }
}
