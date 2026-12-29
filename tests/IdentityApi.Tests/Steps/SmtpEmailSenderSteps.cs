using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IdentityApi.Email;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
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

    private readonly StringBuilder _data = new();
    private bool _authReceived;
    private string? _userName;
    private string? _password;

    [When("以帳號 \"([^\"]*)\" 與密碼 \"([^\"]*)\" 透過 SmtpEmailSender 寄信")]
    public Task When以帳密寄信(string userName, string password)
    {
        (this._userName, this._password) = (userName, password);
        return this.SendCapturedAsync("驗證身分", fromName: null);
    }

    [Then("^SMTP 伺服器(應|不應)收到身分驗證指令$")]
    public void Then身分驗證指令(string expectation) => Assert.Equal(expectation == "應", this._authReceived);

    [Given("一個會保存信件內容的本機 SMTP 伺服器")]
    public void Given保存信件的Smtp伺服器()
    {
        this._listener = new TcpListener(IPAddress.Loopback, 0);
        this._listener.Start();
        this._port = ((IPEndPoint)this._listener.LocalEndpoint).Port;
        this._acceptTask = this.CaptureAsync();
    }

    [When("透過 SmtpEmailSender 寄出內文 \"([^\"]*)\"")]
    public Task When寄出內文(string body) => this.SendCapturedAsync(body, fromName: null);

    [When("透過 SmtpEmailSender 以寄件者名稱 \"([^\"]*)\" 寄信")]
    public Task When指定寄件者名稱寄信(string fromName) => this.SendCapturedAsync("審核通知", fromName);

    [Then("收到的信件應為純文字")]
    public void Then純文字()
    {
        var message = this.ReceivedMessage();
        Assert.Null(message.HtmlBody);
        Assert.NotNull(message.TextBody);
    }

    [Then("收到的信件寄件者名稱應為 \"([^\"]*)\"")]
    public void Then寄件者名稱(string name) => Assert.Equal(name, this.ReceivedMessage().From.Mailboxes.Single().Name);

    private Task SendCapturedAsync(string body, string? fromName)
    {
        IEmailSender sender = this.CreateSender();
        return sender.SendAsync("capture@example.com", "Test Subject", body, fromName, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
    }

    private MimeMessage ReceivedMessage() => MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(this._data.ToString())));

    private async Task CaptureAsync()
    {
        using var client = await this._listener!.AcceptTcpClientAsync(this._serverCts.Token);
        using var reader = new StreamReader(client.GetStream());
        await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 localhost ESMTP");
        var inData = false;
        while (await reader.ReadLineAsync(this._serverCts.Token) is { } line)
        {
            if (inData)
            {
                if (line != ".")
                {
                    this._data.Append(line).Append("\r\n");
                    continue;
                }

                inData = false;
                await writer.WriteLineAsync("250 OK");
            }
            else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                inData = true;
                await writer.WriteLineAsync("354 go");
            }
            else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("221 bye");
                return;
            }
            else if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("250-localhost");
                await writer.WriteLineAsync("250 AUTH PLAIN");
            }
            else if (line.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase))
            {
                this._authReceived = true;
                await writer.WriteLineAsync("235 ok");
            }
            else
            {
                await writer.WriteLineAsync("250 OK");
            }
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
            UserName = this._userName,
            Password = this._password,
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
