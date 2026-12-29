using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IdentityApi.Email;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Tests.Support;
using IdentityApi.Workers;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class EmailDispatchWorkerResilienceSteps(PostgreSqlTestBase testBase)
{
    private readonly string _databaseName = $"email_resilience_{Guid.NewGuid():N}";
    private readonly OutboxFailureInterceptor _interceptor = new();
    private string? _connectionString;
    private IHostApplicationLifetime? _lifetime;
    private ServiceProvider? _workerServices;
    private EmailDispatchWorker? _worker;
    private BlockingEmailSender? _blockingSender;
    private CountingEmailSender? _countingSender;
    private SignalingFakeTimeProvider? _fakeTimeProvider;
    private RecordingLogger<EmailDispatchWorker>? _recordingLogger;
    private RecordingLogger<SmtpEmailSender>? _smtpLogger;
    private Guid _trackedOutboxId;
    private FakeSmtpServer? _fakeSmtpServer;

    [AfterScenario("email-dispatch-resilience")]
    public async Task 清除獨立資料庫()
    {
        if (this._worker is not null)
        {
            this._worker.Dispose();
        }

        if (this._workerServices is not null)
        {
            await this._workerServices.DisposeAsync();
        }

        this._fakeSmtpServer?.Dispose();

        if (this._connectionString is null)
        {
            return;
        }

        await testBase.StopAsync();
        await using (var conn = new NpgsqlConnection(this._connectionString))
        {
            NpgsqlConnection.ClearPool(conn);
        }

        await using var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await adminConn.OpenAsync();
        await using var cmd = adminConn.CreateCommand();
        cmd.CommandText = $"drop database if exists {this._databaseName} with (force)";
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task SetupIsolatedDatabaseWithOutboxAsync(string email, bool withOAuthMigrations)
    {
        await using (var adminConn = new NpgsqlConnection(TestRunHooks.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = $"create database {this._databaseName}";
            await cmd.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString)
        {
            Database = this._databaseName,
        };
        this._connectionString = builder.ConnectionString;

        var identityOptions = new DbContextOptionsBuilder<IdentityApiDbContext>()
            .UseNpgsql(this._connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using (var db = new IdentityApiDbContext(identityOptions))
        {
            await db.Database.MigrateAsync();
            this._trackedOutboxId = Guid.NewGuid();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = this._trackedOutboxId,
                ToEmail = email,
                Subject = "Resilience Test",
                Body = "Body",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        if (withOAuthMigrations)
        {
            var oauthOptions = new DbContextOptionsBuilder<AuthServerDbContext>()
                .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention()
                .UseOpenIddict()
                .Options;
            await using var oauthDb = new AuthServerDbContext(oauthOptions);
            await oauthDb.Database.MigrateAsync();
        }
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且模擬資料庫對 Outbox 查詢暫時失敗 (\\d+) 次")]
    public async Task Given獨立資料庫與待派發信件及模擬失敗(string email, int failureCount)
    {
        await this.SetupIsolatedDatabaseWithOutboxAsync(email, withOAuthMigrations: true);

        this._interceptor.Arm(failureCount);
        await testBase.StartAsync(factory => factory.DbInterceptors.Add(this._interceptor), this._connectionString);
        try
        {
            this._lifetime = testBase.Factory.Services.GetRequiredService<IHostApplicationLifetime>();
        }
        catch (ObjectDisposedException)
        {
            // 若在 StartAsync 返回前即觸發 StopHost，Services 可能已被釋放。
            this._lifetime = null;
        }
    }

    [When("EmailDispatchWorker 執行輪詢並遭遇資料庫例外")]
    public async Task WhenWorker執行輪詢並遭遇資料庫例外()
    {
        for (var i = 0; i < 100; i++)
        {
            if (this._interceptor.TriggeredCount > 0 || this._lifetime is null || this._lifetime.ApplicationStopping.IsCancellationRequested)
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(this._interceptor.TriggeredCount > 0, "預期 EmailDispatchWorker 應已執行查詢並觸發模擬的資料庫例外");

        for (var i = 0; i < 100; i++)
        {
            if (HasRetryWarning(testBase.Factory.Logs) || this._lifetime is null || this._lifetime.ApplicationStopping.IsCancellationRequested)
            {
                break;
            }

            await Task.Delay(50);
        }
    }

    [Then("identity-api 服務應維持運作且未觸發停機")]
    public void Then服務應維持運作且未觸發停機()
    {
        Assert.False(this._lifetime is null || this._lifetime.ApplicationStopping.IsCancellationRequested, "EmailDispatchWorker 遭遇資料庫例外不應觸發 StopHost");
    }

    [Then("呼叫 GET /health 應回應 (\\d+)")]
    public async Task Then呼叫Health應回應(int expectedStatusCode)
    {
        var response = await testBase.Client.GetAsync("/health");
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
    }

    [Then("服務日誌應記錄警告並於下個週期重試")]
    public void Then服務日誌應記錄警告並於下個週期重試()
    {
        Assert.True(HasRetryWarning(testBase.Factory.Logs), "預期應記錄 Warning 等級且包含「下個週期重試」的日誌");
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件尚未完成派發")]
    public async Task ThenOutbox信件尚未完成派發(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.Null(message.ProcessedAt);
    }

    [When("資料庫恢復正常並推進至下一個寄信輪詢週期")]
    public async Task When資料庫恢復正常並推進至下一個寄信輪詢週期()
    {
        for (var i = 0; i < 60; i++)
        {
            testBase.TimeProvider.Advance(TimeSpan.FromSeconds(5) + TimeSpan.FromMilliseconds(100));
            await Task.Delay(50);
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            if (await db.OutboxMessages.AnyAsync(m => m.ProcessedAt != null))
            {
                break;
            }
        }
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件應已完成派發")]
    public async Task ThenOutbox信件應已完成派發(string email)
    {
        var services = (IServiceProvider?)this._workerServices ?? testBase.Factory.Services;
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.NotNull(message.ProcessedAt);
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且寄信服務會等待停機取消")]
    public async Task Given獨立資料庫與等待停機取消的寄信服務(string email)
    {
        await this.SetupIsolatedDatabaseWithOutboxAsync(email, withOAuthMigrations: false);

        this._blockingSender = new BlockingEmailSender();
        this._recordingLogger = new RecordingLogger<EmailDispatchWorker>();
        this._workerServices = new ServiceCollection()
            .AddDbContext<IdentityApiDbContext>(options =>
                options.UseNpgsql(this._connectionString!).UseSnakeCaseNamingConvention())
            .AddSingleton<IEmailSender>(this._blockingSender)
            .BuildServiceProvider();

        this._worker = new EmailDispatchWorker(
            this._workerServices.GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            this._recordingLogger);
    }

    [When("EmailDispatchWorker 進入寄信後立即觸發服務停機")]
    public async Task When進入寄信後立即觸發服務停機()
    {
        await this._worker!.StartAsync(CancellationToken.None);
        await this._blockingSender!.EnteredSend.WaitAsync(TimeSpan.FromSeconds(5));
        await this._worker.StopAsync(CancellationToken.None);
    }

    [Then("EmailDispatchWorker 不應記錄任何警告日誌")]
    public void Then不應記錄任何警告日誌()
    {
        Assert.DoesNotContain(this._recordingLogger!.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件 RetryCount 應仍為 (\\d+)")]
    public async Task ThenOutbox信件RetryCount應仍為(string email, int expectedRetryCount)
    {
        using var scope = this._workerServices!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.Equal(expectedRetryCount, message.RetryCount);
        Assert.Null(message.ProcessedAt);
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件 AttemptCount 應仍為 (\\d+)")]
    public async Task ThenOutbox信件AttemptCount應仍為(string email, int expectedAttemptCount)
    {
        using var scope = this._workerServices!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.Equal(expectedAttemptCount, message.AttemptCount);
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且模擬寄出後寫回持續失敗")]
    public async Task Given獨立資料庫與模擬寄出後寫回持續失敗(string email)
    {
        await this.SetupIsolatedDatabaseWithOutboxAsync(email, withOAuthMigrations: false);

        var startTime = DateTimeOffset.UtcNow;
        this._fakeTimeProvider = new SignalingFakeTimeProvider(startTime);
        this._countingSender = new CountingEmailSender(this._fakeTimeProvider, startTime);
        this._recordingLogger = new RecordingLogger<EmailDispatchWorker>();
        var writebackFailureInterceptor = new OutboxWritebackFailureInterceptor();

        this._workerServices = new ServiceCollection()
            .AddDbContext<IdentityApiDbContext>(options =>
                options.UseNpgsql(this._connectionString!)
                    .UseSnakeCaseNamingConvention()
                    .AddInterceptors(writebackFailureInterceptor))
            .AddSingleton<IEmailSender>(this._countingSender)
            .BuildServiceProvider();

        this._worker = new EmailDispatchWorker(
            this._workerServices.GetRequiredService<IServiceScopeFactory>(),
            this._fakeTimeProvider,
            this._recordingLogger);
    }

    [When("EmailDispatchWorker 連續輪詢 (\\d+) 個 5 秒週期")]
    public async Task WhenWorker連續輪詢多個週期(int cycles)
    {
        await this._worker!.StartAsync(CancellationToken.None);

        for (var i = 0; i < cycles; i++)
        {
            Assert.True(await this._fakeTimeProvider!.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), $"第 {i + 1} 輪輪詢逾時");
            this._fakeTimeProvider.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.True(await this._fakeTimeProvider!.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), "最後一輪輪詢逾時");
        await this._worker.StopAsync(CancellationToken.None);
    }

    [Then("寄給 \"([^\"]*)\" 的實際寄信時間點應為第 \"([^\"]*)\" 秒")]
    public void Then實際寄信時間點應為第(string email, string expectedSecondsCsv)
    {
        var expected = expectedSecondsCsv.Split(',').Select(int.Parse).ToArray();
        var actual = this._countingSender!.SentSecondsFor(email);
        Assert.Equal(expected, actual);
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段中斷連線")]
    public Task Given獨立資料庫與Quit中斷連線的Smtp伺服器(string email) =>
        this.SetupSmtpWorkerAsync(email, FakeSmtpQuitBehavior.CloseWithoutReply);

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段保持靜默")]
    public Task Given獨立資料庫與Quit保持靜默的Smtp伺服器(string email) =>
        this.SetupSmtpWorkerAsync(email, FakeSmtpQuitBehavior.HoldFirstQuitThenReply);

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段保持靜默且 SMTP 逾時為 (\\d+) 毫秒")]
    public Task Given獨立資料庫與Quit保持靜默且逾時的Smtp伺服器(string email, int timeoutMs) =>
        this.SetupSmtpWorkerAsync(email, FakeSmtpQuitBehavior.HoldFirstQuitThenReply, timeoutMs);

    [When("EmailDispatchWorker 執行輪詢並在失敗後推進時間至退避週期再次輪詢")]
    public async Task WhenWorker執行輪詢並在失敗後推進時間再次輪詢()
    {
        await this._worker!.StartAsync(CancellationToken.None);
        Assert.True(await this._fakeTimeProvider!.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), "第一輪輪詢逾時");

        this._fakeTimeProvider.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await this._fakeTimeProvider.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), "退避重試輪詢逾時");

        await this._worker.StopAsync(CancellationToken.None);
    }

    [When("EmailDispatchWorker 寄出信件進入 QUIT 階段後觸發停機，並重新啟動新的 EmailDispatchWorker 執行輪詢")]
    public async Task WhenWorker進入Quit後停機並重啟再次輪詢()
    {
        await this._worker!.StartAsync(CancellationToken.None);
        await this._fakeSmtpServer!.FirstQuitEntered.WaitAsync(TimeSpan.FromSeconds(5));
        await this._worker.StopAsync(CancellationToken.None);
        this._worker.Dispose();

        this._worker = this.CreateSmtpWorker();
        await this._worker.StartAsync(CancellationToken.None);
        Assert.True(await this._fakeTimeProvider!.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), "重啟後輪詢逾時");
        await this._worker.StopAsync(CancellationToken.None);
    }

    [Then("本機 SMTP 伺服器應只收到 (\\d+) 封信件")]
    public void ThenSmtp伺服器應收到指定封數(int expectedCount)
    {
        Assert.Equal(expectedCount, this._fakeSmtpServer!.ReceivedMessageCount);
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 信件 RetryCount 應為 (\\d+)")]
    public async Task ThenOutbox信件RetryCount應為(string email, int expectedRetryCount)
    {
        using var scope = this._workerServices!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.Equal(expectedRetryCount, message.RetryCount);
    }

    private async Task SetupSmtpWorkerAsync(string email, FakeSmtpQuitBehavior quitBehavior, int timeoutMs = 120_000)
    {
        await this.SetupIsolatedDatabaseWithOutboxAsync(email, withOAuthMigrations: false);

        this._fakeSmtpServer = new FakeSmtpServer(quitBehavior);
        this._fakeTimeProvider = new SignalingFakeTimeProvider(DateTimeOffset.UtcNow);
        this._recordingLogger = new RecordingLogger<EmailDispatchWorker>();
        this._smtpLogger = new RecordingLogger<SmtpEmailSender>();

        var smtpOptions = Options.Create(new SmtpOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = this._fakeSmtpServer.Port,
            Security = SecureSocketOptions.None,
            FromEmail = "noreply@example.com",
            FromName = "Test",
            TimeoutMs = timeoutMs,
        });

        this._workerServices = new ServiceCollection()
            .AddDbContext<IdentityApiDbContext>(options =>
                options.UseNpgsql(this._connectionString!).UseSnakeCaseNamingConvention())
            .AddSingleton<IEmailSender>(new SmtpEmailSender(smtpOptions, this._smtpLogger))
            .BuildServiceProvider();

        this._worker = this.CreateSmtpWorker();
    }

    private EmailDispatchWorker CreateSmtpWorker() => new(
        this._workerServices!.GetRequiredService<IServiceScopeFactory>(),
        this._fakeTimeProvider!,
        this._recordingLogger!);

    private enum FakeSmtpQuitBehavior
    {
        CloseWithoutReply,
        HoldFirstQuitThenReply,
        NormalReply,
        RejectRcptWithRecipientEmail,
    }

    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _firstQuitEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly FakeSmtpQuitBehavior _quitBehavior;
        private int _receivedMessageCount;
        private int _quitCount;

        public FakeSmtpServer(FakeSmtpQuitBehavior quitBehavior)
        {
            this._quitBehavior = quitBehavior;
            this._listener.Start();
            this.Port = ((IPEndPoint)this._listener.LocalEndpoint).Port;
            _ = this.AcceptLoopAsync();
        }

        public int Port { get; }
        public int ReceivedMessageCount => Volatile.Read(ref this._receivedMessageCount);
        public Task FirstQuitEntered => this._firstQuitEntered.Task;

        private async Task AcceptLoopAsync()
        {
            while (!this._cts.IsCancellationRequested)
            {
                try
                {
                    var client = await this._listener.AcceptTcpClientAsync(this._cts.Token);
                    _ = this.HandleClientAsync(client);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    break;
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true))
            using (var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" })
            {
                try
                {
                    await writer.WriteLineAsync("220 localhost ESMTP");
                    var inData = false;

                    while (await reader.ReadLineAsync(this._cts.Token) is { } line)
                    {
                        if (inData)
                        {
                            if (line == ".")
                            {
                                inData = false;
                                Interlocked.Increment(ref this._receivedMessageCount);
                                await writer.WriteLineAsync("250 OK");
                            }

                            continue;
                        }

                        if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                        {
                            await writer.WriteLineAsync("250-localhost");
                            await writer.WriteLineAsync("250 SIZE 35882577");
                        }
                        else if (this._quitBehavior == FakeSmtpQuitBehavior.RejectRcptWithRecipientEmail
                            && line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                        {
                            await writer.WriteLineAsync($"550 5.1.1 {line[8..].Trim()} User unknown");
                        }
                        else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                        {
                            inData = true;
                            await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        }
                        else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                        {
                            var quitNumber = Interlocked.Increment(ref this._quitCount);
                            this._firstQuitEntered.TrySetResult();

                            if (this._quitBehavior == FakeSmtpQuitBehavior.CloseWithoutReply)
                            {
                                client.Close();
                                break;
                            }

                            if (this._quitBehavior == FakeSmtpQuitBehavior.HoldFirstQuitThenReply && quitNumber == 1)
                            {
                                await Task.Delay(Timeout.Infinite, this._cts.Token);
                                break;
                            }

                            await writer.WriteLineAsync("221 Bye");
                            break;
                        }
                        else
                        {
                            await writer.WriteLineAsync("250 OK");
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        public void StopListening() => this._listener.Stop();

        public void Dispose()
        {
            this._cts.Cancel();
            this._listener.Stop();
            this._cts.Dispose();
        }
    }

    private static bool HasRetryWarning(ConcurrentQueue<CapturedLogEntry> logs) =>
        logs.Any(log => log.Level == LogLevel.Warning && log.Message.Contains("下個週期重試", StringComparison.Ordinal));

    private sealed class OutboxFailureInterceptor : DbCommandInterceptor
    {
        private int _remainingFailures;
        private int _triggeredCount;

        public int TriggeredCount => Volatile.Read(ref this._triggeredCount);

        public void Arm(int failures)
        {
            Volatile.Write(ref this._remainingFailures, failures);
            Volatile.Write(ref this._triggeredCount, 0);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("outbox_messages", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Decrement(ref this._remainingFailures) >= 0)
            {
                Interlocked.Increment(ref this._triggeredCount);
                throw new PostgresException("sorry, too many clients already", "FATAL", "FATAL", "53300");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class BlockingEmailSender : IEmailSender
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task EnteredSend => this._entered.Task;

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            this._entered.TrySetResult();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    [Given("獨立資料庫有一筆待派發的含驗證碼 \"([^\"]*)\" Outbox 信件給 \"([^\"]*)\"，且本機 SMTP 伺服器正常收信")]
    public async Task Given待派發含驗證碼信件與正常Smtp(string code, string email)
    {
        await this.SetupSmtpWorkerWithCodeAsync(email, code, FakeSmtpQuitBehavior.NormalReply);
    }

    [Given("獨立資料庫有一筆待派發的含驗證碼 \"([^\"]*)\" Outbox 信件給 \"([^\"]*)\"，且本機 SMTP 伺服器在收件階段回傳含收件人地址的 550 錯誤")]
    public async Task Given待派發含驗證碼信件與550錯誤Smtp(string code, string email)
    {
        await this.SetupSmtpWorkerWithCodeAsync(email, code, FakeSmtpQuitBehavior.RejectRcptWithRecipientEmail);
    }

    [When("EmailDispatchWorker 執行一次輪詢派發信件")]
    public async Task WhenWorker執行一次輪詢()
    {
        await this._worker!.StartAsync(CancellationToken.None);
        Assert.True(await this._fakeTimeProvider!.WaitForNextPollAsync(TimeSpan.FromSeconds(5)), "輪詢逾時");
        await this._worker.StopAsync(CancellationToken.None);
    }

    [Then("寄信成功日誌應包含該封 Outbox 信件的識別碼")]
    public void Then寄信成功日誌應包含信件識別碼()
    {
        var idText = this._trackedOutboxId.ToString();
        Assert.NotEmpty(this._smtpLogger!.Entries);
        Assert.Contains(this._smtpLogger.Entries, e => e.Message.Contains(idText, StringComparison.OrdinalIgnoreCase));
    }

    [Then("寄信失敗應只由 Worker 記一筆含信件識別碼的 Error 日誌")]
    public void Then寄信失敗只記一筆()
    {
        Assert.DoesNotContain(this._smtpLogger!.Entries, e => e.Level >= LogLevel.Warning);
        var entry = Assert.Single(this._recordingLogger!.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains(this._trackedOutboxId.ToString(), entry.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Then("寄信失敗日誌屬性 \"([^\"]*)\" 應為 \"([^\"]*)\"")]
    public void Then寄信失敗日誌屬性(string property, string expected)
    {
        var entry = Assert.Single(this._recordingLogger!.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(expected, entry.Properties.SingleOrDefault(p => p.Key == property).Value?.ToString());
    }

    [Then("寄給 \"([^\"]*)\" 的 Outbox 錯誤摘要應為 \"([^\"]*)\"")]
    public async Task Then錯誤摘要應為(string email, string expected)
    {
        using var scope = this._workerServices!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ToEmail == email);
        Assert.Equal(expected, message.ErrorMessage);
    }

    [Given("獨立資料庫有一筆待派發的 Outbox 信件給 \"([^\"]*)\"，且 SMTP 連接埠無人監聽")]
    public async Task Given無人監聽的Smtp(string email)
    {
        await this.SetupSmtpWorkerAsync(email, FakeSmtpQuitBehavior.NormalReply);
        this._fakeSmtpServer!.StopListening();
    }

    [Then("寄信相關日誌不應包含 \"([^\"]*)\" 或 \"([^\"]*)\"")]
    public void Then寄信日誌不應包含(string first, string second)
    {
        var allEntries = this._recordingLogger!.Entries.Concat(this._smtpLogger!.Entries).ToList();
        Assert.All(allEntries, entry =>
        {
            Assert.False(entry.ContainsText(first), $"日誌（含訊息/屬性/Scope/例外）不應包含 {first}：{entry.Message} / {entry.Exception}");
            Assert.False(entry.ContainsText(second), $"日誌（含訊息/屬性/Scope/例外）不應包含 {second}：{entry.Message} / {entry.Exception}");
        });
    }

    private async Task SetupSmtpWorkerWithCodeAsync(string email, string code, FakeSmtpQuitBehavior quitBehavior)
    {
        await this.SetupSmtpWorkerAsync(email, quitBehavior);
        using var scope = this._workerServices!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msg = await db.OutboxMessages.SingleAsync(m => m.ToEmail == email);
        msg.Body = $"您的驗證碼為 {code}，請勿提供他人。";
        await db.SaveChangesAsync();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private static readonly AsyncLocal<System.Collections.Immutable.ImmutableStack<object>?> CurrentScopes = new();

        public ConcurrentQueue<CapturedLogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            var previous = CurrentScopes.Value;
            CurrentScopes.Value = (previous ?? System.Collections.Immutable.ImmutableStack<object>.Empty).Push(state);
            return new ScopeGuard(previous);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToArray()
                : [];
            var scopes = CurrentScopes.Value is { IsEmpty: false } stack
                ? stack.Reverse().ToArray()
                : [];
            this.Entries.Enqueue(new CapturedLogEntry(eventId, formatter(state, exception), logLevel, properties, scopes, exception));
        }

        private sealed class ScopeGuard(System.Collections.Immutable.ImmutableStack<object>? previous) : IDisposable
        {
            public void Dispose() => CurrentScopes.Value = previous;
        }
    }

    private sealed class SignalingFakeTimeProvider(DateTimeOffset startDateTime) : FakeTimeProvider(startDateTime)
    {
        private readonly SemaphoreSlim _delayEntered = new(0);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            this._delayEntered.Release();
            return timer;
        }

        public Task<bool> WaitForNextPollAsync(TimeSpan timeout) => this._delayEntered.WaitAsync(timeout);
    }

    private sealed class CountingEmailSender(TimeProvider timeProvider, DateTimeOffset startTime) : IEmailSender
    {
        private readonly ConcurrentDictionary<string, ConcurrentQueue<int>> _sentSeconds = new(StringComparer.OrdinalIgnoreCase);

        public int[] SentSecondsFor(string email) =>
            this._sentSeconds.TryGetValue(email, out var queue) ? queue.ToArray() : [];

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            var elapsedSeconds = (int)(timeProvider.GetUtcNow() - startTime).TotalSeconds;
            var queue = this._sentSeconds.GetOrAdd(toEmail, _ => new ConcurrentQueue<int>());
            queue.Enqueue(elapsedSeconds);
            return Task.CompletedTask;
        }
    }

    private sealed class OutboxWritebackFailureInterceptor : DbCommandInterceptor
    {
        private static bool IsProcessedAtUpdate(DbCommand command) =>
            command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains("outbox_messages", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains("processed_at", StringComparison.OrdinalIgnoreCase);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsProcessedAtUpdate(command))
            {
                throw new PostgresException("simulated writeback failure", "FATAL", "FATAL", "53300");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (IsProcessedAtUpdate(command))
            {
                throw new PostgresException("simulated writeback failure", "FATAL", "FATAL", "53300");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
