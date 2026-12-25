using System.Net;
using System.Net.Sockets;

namespace AdminApi.Tests.Support;

// 收到 QUIT 後不回應，直到客戶端自己放棄連線；rejectMessage 為真時在 DATA 結尾拒收；silent 為真時接受連線後完全不回應。
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly bool _rejectMessage;
    private readonly bool _silent;
    private int _connectionCount;
    private int _receivedMessageCount;
    private bool _quitReceived;

    public FakeSmtpServer(bool rejectMessage = false, bool silent = false)
    {
        this._silent = silent;
        this._rejectMessage = rejectMessage;
        this._listener.Start();
        _ = this.ServeAsync();
    }

    public int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public int ConnectionCount => Volatile.Read(ref this._connectionCount);

    public int ReceivedMessageCount => Volatile.Read(ref this._receivedMessageCount);

    public bool QuitReceived => Volatile.Read(ref this._quitReceived);

    public void Dispose() => this._listener.Stop();

    // 一個情境只寄一封信，接一條連線就夠。
    private async Task ServeAsync()
    {
        try
        {
            using var client = await this._listener.AcceptTcpClientAsync();
            Interlocked.Increment(ref this._connectionCount);
            using var reader = new StreamReader(client.GetStream());
            await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
            if (!this._silent)
            {
                await writer.WriteLineAsync("220 localhost ESMTP");
            }

            var inData = false;
            var quit = false;
            while (await reader.ReadLineAsync() is { } line)
            {
                if (quit)
                {
                    continue;
                }

                if (inData)
                {
                    if (line == ".")
                    {
                        inData = false;
                        if (this._rejectMessage)
                        {
                            await writer.WriteLineAsync("554 Transaction failed");
                        }
                        else
                        {
                            Interlocked.Increment(ref this._receivedMessageCount);
                            await writer.WriteLineAsync("250 OK");
                        }
                    }
                }
                else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    inData = true;
                    await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                }
                else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    quit = true;
                    Volatile.Write(ref this._quitReceived, true);
                }
                else
                {
                    await writer.WriteLineAsync("250 OK");
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
        {
        }
    }
}
