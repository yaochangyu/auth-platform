using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using IdentityApi.Email;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reqnroll;
using Xunit;

namespace IdentityApi.Tests.Steps;

[Binding]
public sealed class SmtpEmailSenderSteps : IDisposable
{
    private readonly CancellationTokenSource _serverCts = new();
    private readonly TaskCompletionSource _accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly RecordingLogger<SmtpEmailSender> _logger = new();

    private TcpListener? _listener;
    private TcpClient? _acceptedClient;
    private Task? _acceptTask;
    private int _port;
    private Exception? _caughtException;

    [Given("一個會在連線後保持靜默等待的本機 SMTP 伺服器")]
    public void Given靜默等待的Smtp伺服器() => this.StartSmtpListener(closeImmediately: false);

    [Given("一個會在連線後立即中斷的本機 SMTP 伺服器")]
    public void Given立即中斷的Smtp伺服器() => this.StartSmtpListener(closeImmediately: true);

    [When("透過 SmtpEmailSender 寄信並在連線建立後觸發停機取消")]
    public async Task When寄信並在連線建立後觸發停機取消()
    {
        var sender = this.CreateSender();
        using var shutdownCts = new CancellationTokenSource();

        var sendTask = sender.SendAsync("shutdown@example.com", "Test Subject", "Test Body", shutdownCts.Token);
        await this._accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        shutdownCts.Cancel();

        try
        {
            await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            this._caughtException = ex;
        }
    }

    [When("透過 SmtpEmailSender 寄信且未觸發取消")]
    public async Task When寄信且未觸發取消()
    {
        var sender = this.CreateSender();
        try
        {
            await sender.SendAsync("error@example.com", "Test Subject", "Test Body", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            this._caughtException = ex;
        }
    }

    [Then("SmtpEmailSender 應拋出 OperationCanceledException")]
    public void Then應拋出OperationCanceledException() =>
        Assert.IsAssignableFrom<OperationCanceledException>(this._caughtException);

    [Then("SmtpEmailSender 不應記錄任何 Error 日誌")]
    public void Then不應記錄任何Error日誌() =>
        Assert.DoesNotContain(this._logger.Entries, entry => entry.Level >= LogLevel.Error);

    [Then("SmtpEmailSender 應拋出寄信失敗例外")]
    public void Then應拋出寄信失敗例外()
    {
        Assert.NotNull(this._caughtException);
        Assert.False(this._caughtException is OperationCanceledException, "非取消情境不應拋出 OperationCanceledException");
    }

    [Then("SmtpEmailSender 應記錄 Error 日誌")]
    public void Then應記錄Error日誌() =>
        Assert.Contains(this._logger.Entries, entry => entry.Level >= LogLevel.Error);

    private void StartSmtpListener(bool closeImmediately)
    {
        this._listener = new TcpListener(IPAddress.Loopback, 0);
        this._listener.Start();
        this._port = ((IPEndPoint)this._listener.LocalEndpoint).Port;

        this._acceptTask = Task.Run(async () =>
        {
            try
            {
                var client = await this._listener.AcceptTcpClientAsync(this._serverCts.Token);
                if (closeImmediately)
                {
                    this._accepted.TrySetResult();
                    client.Close();
                }
                else
                {
                    this._acceptedClient = client;
                    this._accepted.TrySetResult();
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private SmtpEmailSender CreateSender()
    {
        var options = Options.Create(new SmtpOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = this._port,
            Security = SecureSocketOptions.None,
        });
        return new SmtpEmailSender(options, this._logger);
    }

    public void Dispose()
    {
        this._serverCts.Cancel();
        this._acceptedClient?.Dispose();
        this._listener?.Stop();
        this._serverCts.Dispose();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            this.Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
