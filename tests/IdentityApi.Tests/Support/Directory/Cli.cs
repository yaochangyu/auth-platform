using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace IdentityApi.Tests.Support.OpenLdap;

public sealed record CliResult(int ExitCode, string Output, string Error);

/// <summary>Directory 情境用的 docker／git／dotnet 呼叫與主機埠號配置。</summary>
public static class Cli
{
    private static readonly HashSet<int> Handed = [];

    public static string RepositoryRoot { get; } = FindRoot();

    /// <summary>由 repo 路徑算出的固定值（FNV-1a），用來區分同一台主機上的多個 worktree。</summary>
    public static uint WorktreeId { get; } =
        RepositoryRoot.Aggregate(2166136261u, (hash, c) => unchecked((hash ^ c) * 16777619u));

    public static int PortBase { get; } = ResolvePortBase();

    /// <summary>主機埠號從 <see cref="PortBase"/> 起算 100 埠（可用 LDAP_TEST_PORT_BASE 指定，未指定時依 worktree 錯開 26000–31999 區段）。</summary>
    public static int NextPort()
    {
        lock (Handed)
        {
            for (var i = 0; i < 100; i++)
            {
                var port = PortBase + i;
                if (Handed.Contains(port))
                {
                    continue;
                }

                try
                {
                    using var listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                }
                catch (SocketException)
                {
                    continue;
                }

                Handed.Add(port);
                return port;
            }
        }

        throw new InvalidOperationException($"{PortBase}-{PortBase + 99} 沒有可用的埠。");
    }

    /// <summary>釋放已配置的主機埠號，供後續隔離測試重複使用。</summary>
    public static void ReleasePort(int port)
    {
        lock (Handed)
        {
            Handed.Remove(port);
        }
    }

    private static int ResolvePortBase()
    {
        var raw = Environment.GetEnvironmentVariable("LDAP_TEST_PORT_BASE");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 26000 + (int)(WorktreeId % 60) * 100;
        }

        return int.TryParse(raw, out var portBase) && portBase is >= 1024 and <= 65435
            ? portBase
            : throw new InvalidOperationException($"LDAP_TEST_PORT_BASE 無效：{raw}（須為 1024–65435 的整數）。");
    }

    public static async Task<CliResult> TryRunAsync(
        string file,
        IEnumerable<string> arguments,
        string? input = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        using var cancel = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(15));
        var output = process.StandardOutput.ReadToEndAsync(cancel.Token);
        var error = process.StandardError.ReadToEndAsync(cancel.Token);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input), cancel.Token);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(cancel.Token);
            return new CliResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{file} {string.Join(' ', arguments)} 逾時。");
        }
    }

    public static async Task<string> RunAsync(
        string file,
        IEnumerable<string> arguments,
        string? input = null,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var result = await TryRunAsync(file, arguments, input, environment);
        return result.ExitCode == 0
            ? result.Output
            : throw new InvalidOperationException($"{file} {string.Join(' ', arguments)} 失敗（{result.ExitCode}）：{result.Error}\n{result.Output}");
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AuthPlatform.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("找不到 AuthPlatform.slnx。");
    }
}
