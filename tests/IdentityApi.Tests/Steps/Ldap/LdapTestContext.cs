using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using IdentityApi.Tests.Support.OpenLdap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps.LdapLogin;

public sealed class LdapTestContext : IAsyncDisposable
{
    private readonly List<string> _tempFiles = [];
    private bool _ownsServer;

    public LdapServer Server { get; private set; } = null!;

    public string ServicePasswordFile { get; private set; } = string.Empty;

    public HangingTcpProxy? Proxy { get; set; }

    public Dictionary<string, (Guid MemberId, string Email, string Password)> Employees { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? LastEmployeeEmail { get; set; }

    public string? SessionCookie { get; set; }

    public string? OtherSessionCookie { get; set; }

    public string? ChallengeToken { get; set; }

    public string? ChangeToken { get; set; }

    public string? ResetToken { get; set; }

    public string? SignupTicket { get; set; }

    public string? SignupCookie { get; set; }

    public List<int> ParallelStatuses { get; } = [];

    public List<string?> ParallelErrorTypes { get; } = [];

    public async Task EnsureServerAsync(bool isolated)
    {
        if (isolated)
        {
            this.Server = await LdapServer.StartAsync();
            this._ownsServer = true;
        }
        else
        {
            this.Server = await LdapServer.Shared;
            this._ownsServer = false;
        }

        this.ServicePasswordFile = Path.GetTempFileName();
        this._tempFiles.Add(this.ServicePasswordFile);
        await File.WriteAllTextAsync(this.ServicePasswordFile, this.Server.ServicePassword);
    }

    public void ApplyLdapSettings(IdentityApiWebApplicationFactory factory, string? overrideUrl = null, string? overridePasswordFile = null)
    {
        factory.Settings["Ldap:Url"] = overrideUrl ?? $"ldaps://127.0.0.1:{this.Server.Port}";
        factory.Settings["Ldap:BaseDn"] = LdapServer.Base;
        factory.Settings["Ldap:ServiceDn"] = LdapServer.ServiceDn;
        factory.Settings["Ldap:ServicePasswordFile"] = overridePasswordFile ?? this.ServicePasswordFile;
        factory.Settings["Ldap:TrustedCertificatesDirectory"] = this.Server.CaDirectory;
        factory.Settings["Ldap:TimeoutSeconds"] = "5";
    }

    public async Task<(Guid MemberId, DateTimeOffset? LdapChangedAt)> CreateEmployeeAsync(
        PostgreSqlTestBase testBase,
        string email,
        string password,
        bool emailVerified = false,
        bool pwdReset = false,
        int? backdateDays = null,
        string role = MemberRoles.Employee,
        MemberStatus status = MemberStatus.Active,
        bool setDbMirrorNull = false)
    {
        var memberId = Guid.NewGuid();
        var dn = $"uid={memberId:D},{LdapServer.People}";
        var ldif = new StringBuilder()
            .AppendLine($"dn: {dn}")
            .AppendLine("objectClass: inetOrgPerson")
            .AppendLine($"uid: {memberId:D}")
            .AppendLine($"cn: {email}")
            .AppendLine($"sn: Employee")
            .AppendLine($"mail: {email}")
            .AppendLine($"userPassword: {password}");
        if (pwdReset)
        {
            ldif.AppendLine("pwdReset: TRUE");
        }

        await Cli.RunAsync(
            "docker",
            ["exec", "-i", this.Server.Id, "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"],
            ldif.ToString());

        if (backdateDays is { } days)
        {
            var targetTime = DateTimeOffset.UtcNow.AddDays(-days).ToString("yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
            await this.Server.AdminModifyAsync(
                $"dn: {dn}\nchangetype: modify\nreplace: pwdChangedTime\npwdChangedTime: {targetTime}\n");
        }

        var entryUuidRaw = (await this.Server.AdminReadAsync(dn, "entryUUID")).Single();
        var entryUuid = Guid.Parse(entryUuidRaw);
        var changedRaw = (await this.Server.AdminReadAsync(dn, "pwdChangedTime")).FirstOrDefault();
        DateTimeOffset? ldapChangedAt = changedRaw is not null
            ? DateTimeOffset.ParseExact(changedRaw, "yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
            : null;

        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var existing = await dbContext.Members.Where(m => m.Email.ToLower() == email.ToLower()).ToListAsync();
        if (existing.Count > 0)
        {
            dbContext.Members.RemoveRange(existing);
            await dbContext.SaveChangesAsync();
        }
        dbContext.Members.Add(new Member
        {
            Id = memberId,
            Email = email,
            DisplayName = email.Split('@')[0],
            PasswordHash = null,
            AuthSource = AuthSources.Ldap,
            LdapEntryUuid = entryUuid,
            PasswordChangedAt = setDbMirrorNull ? null : ldapChangedAt,
            Status = status,
            Role = role,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            EmailVerifiedAt = emailVerified ? DateTimeOffset.UtcNow : null,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync();

        this.Employees[email] = (memberId, email, password);
        this.LastEmployeeEmail = email;
        return (memberId, ldapChangedAt);
    }

    public async Task<string> LoginAndGetCookieAsync(PostgreSqlTestBase testBase, string email, string password)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { email, password }),
                Encoding.UTF8,
                "application/json"),
        };
        var res = await testBase.Client.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var cookie = ExtractSessionCookie(res);
        Assert.NotNull(cookie);
        return cookie!;
    }

    public static string? ExtractSessionCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return null;
        }

        foreach (var header in cookies)
        {
            if (header.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal))
            {
                return header.Split(';', 2)[0];
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (this.Proxy is not null)
        {
            await this.Proxy.DisposeAsync();
        }

        foreach (var file in this._tempFiles)
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // ignore
            }
        }

        if (this._ownsServer)
        {
            await this.Server.DisposeAsync();
        }
    }
}

/// <summary>在第二條連線（服務帳號 bind 完成後）停止轉送，用於驗證應用程式層逾時與連線回收（A7）。</summary>
public sealed class HangingTcpProxy : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly int _targetPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentBag<(TcpClient Client, TcpClient Server)> _activeConnections = [];
    private readonly TaskCompletionSource _resumeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _connectionCount;
    private int _openConnections;
    private volatile bool _hangSecondAfterBind;
    private Task? _acceptLoop;

    public int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public int ConnectionCount => Volatile.Read(ref this._connectionCount);

    public HangingTcpProxy(int targetPort)
    {
        this._targetPort = targetPort;
        this._listener = new TcpListener(IPAddress.Loopback, 0);
        this._listener.Start();
    }

    public void Start(bool hangSecondAfterBind = true)
    {
        this._hangSecondAfterBind = hangSecondAfterBind;
        this._acceptLoop = Task.Run(this.AcceptLoopAsync);
    }

    public void Resume()
    {
        this._hangSecondAfterBind = false;
        this._resumeTcs.TrySetResult();
    }

    public async Task<bool> WaitUntilActiveConnectionsClosedAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Volatile.Read(ref this._openConnections) == 0)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return Volatile.Read(ref this._openConnections) == 0;
    }

    private async Task AcceptLoopAsync()
    {
        while (!this._cts.IsCancellationRequested)
        {
            try
            {
                var client = await this._listener.AcceptTcpClientAsync(this._cts.Token);
                var idx = Interlocked.Increment(ref this._connectionCount);
                _ = Task.Run(() => this.HandleConnectionAsync(client, idx));
            }
            catch
            {
                break;
            }
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, int connectionIndex)
    {
        var server = new TcpClient();
        var countedOpen = false;
        try
        {
            await server.ConnectAsync(IPAddress.Loopback, this._targetPort, this._cts.Token);
            this._activeConnections.Add((client, server));
            Interlocked.Increment(ref this._openConnections);
            countedOpen = true;

            var cStream = client.GetStream();
            var sStream = server.GetStream();
            var serverResponses = 0;
            var hangMode = this._hangSecondAfterBind && connectionIndex >= 2;

            var sToC = Task.Run(async () =>
            {
                var buf = new byte[8192];
                while (true)
                {
                    var read = await sStream.ReadAsync(buf, this._cts.Token);
                    if (read <= 0) break;
                    Interlocked.Increment(ref serverResponses);
                    await cStream.WriteAsync(buf.AsMemory(0, read), this._cts.Token);
                }
            });

            var cToS = Task.Run(async () =>
            {
                var buf = new byte[8192];
                var appDataCount = 0;
                while (true)
                {
                    var read = await cStream.ReadAsync(buf, this._cts.Token);
                    if (read <= 0) break;
                    // 第 2 條連線（服務帳號）在 TLS handshake 後第 1 筆 0x17 是 BindRequest，第 2 筆之後才是 SearchRequest。
                    if (hangMode && buf[0] == 0x17 && ++appDataCount >= 2 && Volatile.Read(ref serverResponses) >= 2)
                    {
                        await this._resumeTcs.Task.WaitAsync(this._cts.Token);
                    }

                    await sStream.WriteAsync(buf.AsMemory(0, read), this._cts.Token);
                }
            });

            await Task.WhenAny(sToC, cToS);
        }
        catch
        {
            // ignore
        }
        finally
        {
            if (countedOpen)
            {
                Interlocked.Decrement(ref this._openConnections);
            }

            client.Dispose();
            server.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await this._cts.CancelAsync();
        this._listener.Stop();
        this.Resume();
        if (this._acceptLoop is not null)
        {
            try { await this._acceptLoop; } catch { }
        }
        this._cts.Dispose();
    }
}
