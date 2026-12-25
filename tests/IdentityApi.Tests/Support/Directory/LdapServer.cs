using System.DirectoryServices.Protocols;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using LdapProbe;
using Reqnroll;

namespace IdentityApi.Tests.Support.OpenLdap;

/// <summary>以 tools/openldap 自建映像啟動的一套目錄（Testcontainers）。維運操作走容器內 ldapi。</summary>
public sealed class LdapServer : IAsyncDisposable
{
    // 映像名帶 worktree 識別，多個 worktree 同時跑測試不會互相覆蓋。
    public static readonly string Image = $"auth-platform-openldap-test:{Cli.WorktreeId:x8}";
    public const string Base = "dc=auth,dc=1111,dc=com.tw";
    public const string ServiceDn = "cn=identity-api,ou=services," + Base;
    public const string People = "ou=people," + Base;

    private static readonly Lazy<Task> Built = new(() => Cli.RunAsync("docker", ["build", "-q", "-t", Image, "tools/openldap"]));
    private static Lazy<Task<LdapServer>> _shared = new(() => StartAsync());

    private IContainer _container = null!;

    public static Task<LdapServer> Shared => _shared.Value;

    public int Port { get; private set; }

    public string Id => this._container.Id;

    public string CaFile { get; private set; } = string.Empty;

    public string CaDirectory => Path.GetDirectoryName(this.CaFile)!;

    public string ServicePassword { get; set; } = string.Empty;

    public static Task BuildImageAsync() => Built.Value;

    public static async Task<LdapServer> StartAsync(string? dataVolume = null)
    {
        await BuildImageAsync();
        var server = new LdapServer { Port = Cli.NextPort() };
        try
        {
            var builder = new ContainerBuilder(Image)
                .WithPortBinding(server.Port, 636)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted(
                    "ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-b", Base, "-s", "base"));
            if (dataVolume is not null)
            {
                builder = builder.WithVolumeMount(dataVolume, "/var/lib/ldap");
            }

            server._container = builder.Build();
            // 容器啟動即結束時等待策略不會返回，給期限。
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await server._container.StartAsync(deadline.Token);
            server.CaFile = Path.Combine(Directory.CreateTempSubdirectory("ldap-ca-").FullName, "ca.crt");
            await File.WriteAllTextAsync(server.CaFile, await server.ExecAsync("cat", "/ldap-client/ca.crt"));
            server.ServicePassword = await server.ExecAsync("cat", "/ldap-client/service-password");
            return server;
        }
        catch
        {
            if (server._container is not null)
            {
                await server._container.DisposeAsync();
            }

            Cli.ReleasePort(server.Port);
            throw;
        }
    }

    public static async Task StopSharedAsync()
    {
        if (_shared.IsValueCreated)
        {
            await (await _shared.Value).DisposeAsync();
        }
    }

    public Task<string> ExecAsync(params string[] command) => Cli.RunAsync("docker", ["exec", this.Id, .. command]);

    public Task PauseAsync() => this._container.PauseAsync();

    public Task StopAsync() => this._container.StopAsync();

    /// <summary>維運身分執行 LDIF（-e relax 可回填 pwdChangedTime 等操作屬性）。</summary>
    public Task AdminModifyAsync(string ldif) =>
        Cli.RunAsync("docker", ["exec", "-i", this.Id, "ldapmodify", "-e", "relax", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///"], ldif);

    /// <summary>維運身分讀一個條目的單一屬性。</summary>
    public async Task<IReadOnlyList<string>> AdminReadAsync(string dn, string attribute)
    {
        var ldif = await this.ExecAsync(
            "ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-LLL", "-o", "ldif-wrap=no", "-b", dn, "-s", "base", attribute);
        return ldif.Split('\n')
            .Where(line => line.StartsWith(attribute + ":", StringComparison.OrdinalIgnoreCase))
            .Select(line => line[(attribute.Length + 1)..])
            .Select(value => value.StartsWith(':') ? Encoding.UTF8.GetString(Convert.FromBase64String(value[1..].Trim())) : value.Trim())
            .ToList();
    }

    public LdapConnection Connect() => Ldap.Connect("127.0.0.1", this.Port, this.CaDirectory);

    /// <summary>開新連線以指定身分 bind；失敗時丟 LDAP 例外並關閉連線。</summary>
    public LdapConnection Bind(string dn, string password)
    {
        var connection = this.Connect();
        try
        {
            Ldap.Bind(connection, dn, password);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public LdapConnection Service() => this.Bind(ServiceDn, this.ServicePassword);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await this._container.DisposeAsync();
        }
        finally
        {
            Cli.ReleasePort(this.Port);
        }
    }
}

[Binding]
public static class LdapServerHooks
{
    [AfterTestRun]
    public static Task StopAsync() => LdapServer.StopSharedAsync();
}
