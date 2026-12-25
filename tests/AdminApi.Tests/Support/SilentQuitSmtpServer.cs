using System.Net;
using System.Net.Sockets;

namespace AdminApi.Tests.Support;

// 正常收信，但收到 QUIT 後不回應，直到客戶端自己放棄連線。
public sealed class SilentQuitSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _receivedMessageCount;

    public SilentQuitSmtpServer()
    {
        this._listener.Start();
        _ = this.ServeAsync();
    }

    public int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public int ReceivedMessageCount => Volatile.Read(ref this._receivedMessageCount);

    public void Dispose() => this._listener.Stop();

    // 一個情境只寄一封信，接一條連線就夠。
    private async Task ServeAsync()
    {
        try
        {
            using var client = await this._listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream());
            await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
            await writer.WriteLineAsync("220 localhost ESMTP");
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
                        Interlocked.Increment(ref this._receivedMessageCount);
                        await writer.WriteLineAsync("250 OK");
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
