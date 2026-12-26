using System.Net;
using System.Net.Sockets;

namespace AdminApi.Tests.Support;

// 接受連線後完全不回應的 SMTP 伺服器，只計連線數。
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private TcpClient? _client;
    private int _connectionCount;

    public FakeSmtpServer()
    {
        this._listener.Start();
        _ = this.AcceptAsync();
    }

    public int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public int ConnectionCount => Volatile.Read(ref this._connectionCount);

    public void Dispose()
    {
        this._client?.Dispose();
        this._listener.Stop();
    }

    // 一個情境最多寄一封信，接一條連線就夠。
    private async Task AcceptAsync()
    {
        try
        {
            this._client = await this._listener.AcceptTcpClientAsync();
            Interlocked.Increment(ref this._connectionCount);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }
}
