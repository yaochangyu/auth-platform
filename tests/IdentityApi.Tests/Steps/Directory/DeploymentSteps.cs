using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Tests.Support.OpenLdap;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OpenLdap;

/// <summary>compose 編排與版控內容；啟動服務時用獨立專案名稱、port <see cref="Cli.PortBase"/> 起算 100 埠、網段 10.201.120／121。</summary>
[Binding]
[Scope(Tag = "deployment")]
public partial class DeploymentSteps(IReqnrollOutputHelper output)
{
    // 多個 worktree 同時跑部署情境時，以這兩個環境變數換網段。
    private static readonly string FirstPrefix = Environment.GetEnvironmentVariable("LDAP_TEST_NET_PREFIX_1") ?? "10.201.120";
    private static readonly string SecondPrefix = Environment.GetEnvironmentVariable("LDAP_TEST_NET_PREFIX_2") ?? "10.201.121";

    private static readonly string[] PortVariables =
        ["MEMBER_PORT", "AUTH_PORT", "DEVELOPER_PORT", "ADMIN_PORT", "MAILPIT_PORT", "MAILPIT_SMTP_PORT", "SMSPIT_PORT", "DEMO_HUB_PORT"];

    private readonly List<Stack> _stacks = [];
    private JsonElement _config;
    private string _userDn = string.Empty;
    private string _entryUuid = string.Empty;
    private string _caBefore = string.Empty;
    private string _probeOutput = string.Empty;
    private string _oldPassword = string.Empty;

    private Stack First => this._stacks[0];

    [Given("以獨立的 compose 專案名稱啟動 openldap")]
    public async Task GivenOpenLdap() => await this.NewStack(FirstPrefix).ComposeAsync("up", "-d", "--build", "--wait", "openldap");

    [Then("openldap 服務應為健康")]
    public async Task ThenHealthy()
    {
        var service = Assert.Single(await this.First.ServicesAsync());
        Assert.Equal("healthy", service.GetProperty("Health").GetString());
    }

    [Then("openldap 服務不應對主機公開任何 port")]
    public async Task ThenNoPorts()
    {
        var inspect = await this.First.InspectAsync("openldap");
        foreach (var port in inspect.GetProperty("NetworkSettings").GetProperty("Ports").EnumerateObject())
        {
            Assert.Equal(JsonValueKind.Null, port.Value.ValueKind);
        }
    }

    [Then("openldap 的資料與設定應各自存放在具名 volume")]
    public async Task ThenNamedVolumes()
    {
        var mounts = (await this.First.InspectAsync("openldap")).GetProperty("Mounts").EnumerateArray()
            .Where(m => m.GetProperty("Type").GetString() == "volume")
            .ToDictionary(m => m.GetProperty("Destination").GetString()!, m => m.GetProperty("Name").GetString()!);
        Assert.Equal($"{this.First.Project}_ldap-data", mounts["/var/lib/ldap"]);
        Assert.Equal($"{this.First.Project}_ldap-config", mounts["/etc/ldap/slapd.d"]);
    }

    [Given("目錄中有一個測試員工條目")]
    public async Task GivenEntry()
    {
        var uid = Guid.NewGuid().ToString();
        this._userDn = $"uid={uid},{LdapServer.People}";
        var ldif = $"dn: {this._userDn}\nobjectClass: inetOrgPerson\nuid: {uid}\ncn: t\nsn: t\nuserPassword: Passw0rd!P1\n";
        await this.First.ComposeWithInputAsync(ldif, "exec", "-T", "openldap", "ldapadd", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///");
    }

    [When("移除並重新建立 openldap 容器，保留 volume")]
    public async Task WhenRecreate()
    {
        this._entryUuid = await this.ReadEntryUuidAsync();
        this._caBefore = await this.First.ExecAsync("openldap", "cat", "/var/lib/ldap-pki/ca.crt");
        await this.First.ComposeAsync("rm", "-s", "-f", "openldap");
        await this.First.ComposeAsync("up", "-d", "--wait", "openldap");
    }

    [Then("該條目的 entryUUID 應與重建前相同")]
    public async Task ThenSameUuid()
    {
        Assert.Contains("entryUUID:", this._entryUuid);
        Assert.Equal(this._entryUuid, await this.ReadEntryUuidAsync());
    }

    [Then("以該條目原密碼 bind 應成功")]
    public async Task ThenOriginalBinds() => Assert.Contains(this._userDn, await this.First.ExecAsync(
        "openldap", "env", "LDAPTLS_CACERT=/ldap-client/ca.crt",
        "ldapwhoami", "-x", "-H", "ldaps://openldap", "-D", this._userDn, "-w", "Passw0rd!P1"));

    [Then("伺服器憑證應由重建前的同一個 CA 簽發")]
    public async Task ThenSameCa() => Assert.Contains("OK", await this.First.ComposeWithInputAsync(
        this._caBefore,
        "exec", "-T", "openldap", "sh", "-c", "cat >/tmp/old-ca.crt && openssl verify -CAfile /tmp/old-ca.crt /var/lib/ldap-pki/server.crt"));

    [When("在以 identity-api 映像建立的容器中，經 LDAPS 以服務名連上 openldap")]
    public async Task WhenFromIdentityApi()
    {
        var probe = System.IO.Directory.CreateTempSubdirectory("ldap-probe-").FullName;
#pragma warning disable CA1416 // 部署情境要跑 docker compose，只在 Linux 執行
        File.SetUnixFileMode(probe, File.GetUnixFileMode(probe) | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
#pragma warning restore CA1416
        await Cli.RunAsync("dotnet", ["publish", "tests/LdapProbe", "-c", "Release", "-o", probe]);
        await this.First.ComposeAsync("build", "identity-api");

        // 沿用 compose 給 identity-api 的環境變數、唯讀 volume 與 appuser 身分，只換掉進入點。
        this._probeOutput = await this.First.ComposeAsync(
            "run", "--rm", "--no-deps", "-T", "-v", $"{probe}:/probe:ro", "--entrypoint", "dotnet", "identity-api",
            "/probe/LdapProbe.dll", "flow", "openldap", "636", LdapServer.ServiceDn, "/ldap-client/service-password",
            this._userDn, "Passw0rd!P1", "Passw0rd!P2");
        output.WriteLine(this._probeOutput);
    }

    [Then("服務帳號 bind 應成功")]
    public void ThenServiceBound() => Assert.Contains("service-bind ok", this._probeOutput);

    [Then("測試員工以本人身分 bind 並改密碼應成功")]
    public void ThenChanged() => Assert.Contains("change-password ok", this._probeOutput);

    [Then("以新密碼 bind 應成功")]
    public void ThenNewBinds() => Assert.Contains("new-password-bind ok", this._probeOutput);

    [Given("以環境變數指定服務帳號密碼啟動 openldap")]
    public async Task GivenOverride() => await this.StartWithPasswordAsync(this.NewStack(FirstPrefix), Guid.NewGuid().ToString("N"));

    [When("換一個環境變數值重建 openldap")]
    public async Task WhenOverrideRotated()
    {
        this._oldPassword = this.First.Environment["LDAP_SERVICE_PASSWORD"]!;
        await this.StartWithPasswordAsync(this.First, Guid.NewGuid().ToString("N"));
    }

    [Then("服務帳號以指定的值應能 bind")]
    public async Task ThenOverrideBinds() =>
        Assert.Equal(0, await this.ServiceBindAsync(this.First.Environment["LDAP_SERVICE_PASSWORD"]!));

    [Then("舊的值應被拒")]
    public async Task ThenOldRejected() => Assert.Equal(49, await this.ServiceBindAsync(this._oldPassword));

    private async Task StartWithPasswordAsync(Stack stack, string password)
    {
        stack.Environment["LDAP_SERVICE_PASSWORD"] = password;
        await stack.ComposeAsync("up", "-d", "--build", "--wait", "openldap");
    }

    private async Task<int> ServiceBindAsync(string password) => (await Cli.TryRunAsync(
        "docker",
        [
            "compose", "--env-file", "/dev/null", "-p", this.First.Project, "-f", "docker-compose.yml", "exec", "-T",
            "openldap", "env", "LDAPTLS_CACERT=/ldap-client/ca.crt",
            "ldapwhoami", "-x", "-H", "ldaps://openldap", "-D", LdapServer.ServiceDn, "-w", password,
        ],
        environment: this.First.Environment)).ExitCode;

    [When("解析 compose 編排")]
    public async Task WhenParse() => this._config = await ConfigAsync(Stack.Defaults());

    [Then("identity-api 的 depends_on 不應包含 openldap")]
    public void ThenNoDependency()
    {
        var dependsOn = this._config.GetProperty("services").GetProperty("identity-api").GetProperty("depends_on");
        Assert.True(dependsOn.TryGetProperty("postgres", out _));
        Assert.False(dependsOn.TryGetProperty("openldap", out _));
    }

    [Given("第一套以 AUTH_NET_PREFIX \"(.*)\" 與一組測試 port 設定啟動")]
    [Given("第二套以 AUTH_NET_PREFIX \"(.*)\" 與另一組不重複的 port 設定啟動")]
    public async Task GivenStack(string prefix) => await this.NewStack(prefix == "10.201.120" ? FirstPrefix : SecondPrefix)
        .ComposeAsync("up", "-d", "--build", "--wait");

    [Then("兩套有健康檢查的服務都應為健康，其餘都應在執行中")]
    public async Task ThenAllUp()
    {
        foreach (var stack in this._stacks)
        {
            var services = await stack.ServicesAsync();
            Assert.Equal(10, services.Count);
            Assert.All(services, service =>
            {
                Assert.Equal("running", service.GetProperty("State").GetString());
                Assert.Contains(service.GetProperty("Health").GetString(), new[] { "healthy", string.Empty });
            });
        }
    }

    [Then("兩套公開到主機的 port 應全部不重複")]
    public async Task ThenDistinctPorts()
    {
        var ports = new List<int>();
        foreach (var stack in this._stacks)
        {
            var published = (await stack.ServicesAsync())
                .SelectMany(s => s.GetProperty("Publishers").EnumerateArray())
                .Select(p => p.GetProperty("PublishedPort").GetInt32())
                .Where(p => p != 0)
                .Distinct()
                .ToList();
            Assert.Equal(7, published.Count);
            Assert.All(published, p => Assert.InRange(p, Cli.PortBase, Cli.PortBase + 99));
            ports.AddRange(published);
        }

        Assert.Equal(ports.Count, ports.Distinct().Count());
    }

    [Then("兩套的網段、容器與 volume 應各自獨立")]
    public async Task ThenIsolated()
    {
        var subnets = new List<string>();
        var names = new List<string>();
        foreach (var stack in this._stacks)
        {
            subnets.Add((await Cli.RunAsync(
                "docker", ["network", "inspect", $"{stack.Project}_default", "-f", "{{(index .IPAM.Config 0).Subnet}}"])).Trim());
            names.AddRange((await stack.ServicesAsync()).Select(s => s.GetProperty("Name").GetString()!));
            names.AddRange((await Cli.RunAsync(
                    "docker", ["volume", "ls", "-q", "--filter", $"label=com.docker.compose.project={stack.Project}"]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }

        Assert.Equal([$"{FirstPrefix}.0/24", $"{SecondPrefix}.0/24"], subnets);
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Then("兩套的授權伺服器 Discovery 回傳的 issuer 應各自對應自己的 port")]
    public async Task ThenIssuers()
    {
        using var http = new HttpClient();
        foreach (var stack in this._stacks)
        {
            var port = stack.Environment["AUTH_PORT"];
            var json = await http.GetStringAsync($"http://localhost:{port}/.well-known/openid-configuration");
            Assert.Equal($"http://auth.1111.com.tw:{port}/", JsonDocument.Parse(json).RootElement.GetProperty("issuer").GetString());
        }
    }

    [When("在不設定任何 port 與網段變數下解析 compose 編排")]
    public async Task WhenParseDefaults() => this._config = await ConfigAsync(Stack.Defaults());

    [Then("公開到主機的 port 應為 \"(.*)\"")]
    public void ThenPorts(string expected)
    {
        var ports = this._config.GetProperty("services").EnumerateObject()
            .Where(s => s.Value.TryGetProperty("ports", out _))
            .SelectMany(s => s.Value.GetProperty("ports").EnumerateArray())
            .Select(p => int.Parse(p.GetProperty("published").GetString()!))
            .Order();
        Assert.Equal(expected, string.Join(',', ports));
    }

    [Then("網段應為 \"(.*)\"")]
    public void ThenSubnet(string subnet) => Assert.Equal(
        subnet,
        this._config.GetProperty("networks").GetProperty("default").GetProperty("ipam").GetProperty("config")[0]
            .GetProperty("subnet").GetString());

    [Then("套用 demo、e2e 覆寫檔後仍可解析")]
    public async Task ThenOverridesParse()
    {
        var environment = Stack.Defaults();
        foreach (var name in new[] { "MEMBER", "AUTH", "DEVELOPER", "ADMIN", "MAILPIT", "SMSPIT" })
        {
            environment[$"E2E_{name}_PORT"] = "11299";
        }

        foreach (var file in new[] { "docker-compose.demo.yml", "docker-compose.e2e.yml" })
        {
            await ConfigAsync(environment, "-f", "docker-compose.yml", "-f", file);
        }
    }

    [When("檢查 Git 追蹤的檔案與解析前的 compose 編排")]
    public async Task WhenInspectSource() =>
        this._config = await ConfigAsync(Stack.Defaults(), ["-f", "docker-compose.yml"], "--no-interpolate");

    [Then("版控中不應有任何 CA 或伺服器私鑰")]
    public async Task ThenNoKeysInGit()
    {
        var grep = await Cli.TryRunAsync("git", ["grep", "-IlE", "BEGIN ([A-Z]+ )?PRIVATE KEY-----"]);
        Assert.True(grep.ExitCode == 1, grep.Output + grep.Error); // 1＝沒有任何符合
        Assert.Empty((await Cli.RunAsync("git", ["ls-files", "*.key", "*.pem", "*.pfx", "*.p12"])).Trim());
    }

    [Then("compose 編排與版控中不應有 LDAP 服務帳號密碼的值")]
    public async Task ThenNoPasswordInSource()
    {
        var environment = this._config.GetProperty("services").GetProperty("openldap").GetProperty("environment");
        Assert.Equal("${LDAP_SERVICE_PASSWORD:-}", environment.GetProperty("LDAP_SERVICE_PASSWORD").GetString());

        // 版控中任何把密碼設成字面值的寫法（變數代入除外）。
        var grep = await Cli.TryRunAsync(
            "git",
            [
                "grep", "-nIE",
                "-e", "(LDAP_SERVICE_PASSWORD|Ldap__ServicePassword)[=:] *[\"']?[A-Za-z0-9+/]",
                "-e", "\"(LDAP_SERVICE_PASSWORD|Ldap__ServicePassword|ServicePassword)\" *: *\"[^\"$]",
            ]);
        Assert.True(grep.ExitCode == 1, grep.Output + grep.Error);
    }

    [Then("兩套獨立啟動的 openldap，服務帳號密碼應不相同")]
    public async Task ThenDifferentPasswords()
    {
        var passwords = new List<string>();
        foreach (var prefix in new[] { FirstPrefix, SecondPrefix })
        {
            var stack = this.NewStack(prefix);
            await stack.ComposeAsync("up", "-d", "--build", "--wait", "openldap");
            passwords.Add(await stack.ExecAsync("openldap", "cat", "/ldap-client/service-password"));
        }

        Assert.All(passwords, p => Assert.True(p.Length >= 24));
        Assert.NotEqual(passwords[0], passwords[1]);
    }

    [Then("identity-api 的容器不應掛載任何 CA 或伺服器私鑰")]
    public async Task ThenNoKeysInIdentityApi()
    {
        var volumes = this._config.GetProperty("services").GetProperty("identity-api").GetProperty("volumes").ToString();
        Assert.Contains("ldap-client", volumes);
        Assert.DoesNotContain("ldap-pki", volumes);
        var files = await this.First.ExecAsync("openldap", "sh", "-c", "ls /ldap-client; ! grep -l 'PRIVATE KEY' /ldap-client/*");
        Assert.Equal(["ca.crt", "service-password"], files.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Then("openldap 映像的建置層不應含有私鑰或密碼")]
    public async Task ThenCleanLayers()
    {
        await LdapServer.BuildImageAsync();
        var archive = Path.Combine(System.IO.Directory.CreateTempSubdirectory("ldap-image-").FullName, "image.tar");
        try
        {
            await Cli.RunAsync("docker", ["image", "save", "-o", archive, LdapServer.Image]);
            var (layers, findings) = await ScanAsync(archive);
            Assert.True(layers > 0);
            Assert.Empty(findings);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    [AfterScenario]
    public async Task CleanUpAsync()
    {
        foreach (var stack in this._stacks)
        {
            try
            {
                await stack.ComposeAsync("down", "-v", "--rmi", "local", "--remove-orphans");
            }
            finally
            {
                foreach (var name in PortVariables)
                {
                    if (stack.Environment.TryGetValue(name, out var raw) && int.TryParse(raw, out var port))
                    {
                        Cli.ReleasePort(port);
                    }
                }
            }
        }
    }

    [GeneratedRegex(@"BEGIN ([A-Z]+ )?PRIVATE KEY-----\s+[A-Za-z0-9+/=]{40}")]
    private static partial Regex PrivateKey();

    private static async Task<(int Layers, List<string> Findings)> ScanAsync(string archive)
    {
        var layers = 0;
        var findings = new List<string>();
        await using var file = File.OpenRead(archive);
        using var outer = new TarReader(file);
        while (await outer.GetNextEntryAsync() is { } blob)
        {
            if (blob.DataStream is null)
            {
                continue;
            }

            using var content = new MemoryStream();
            await blob.DataStream.CopyToAsync(content);
            content.Position = 0;
            var bytes = content.GetBuffer();
            var gzip = content.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b;
            var isTar = gzip || (content.Length > 262 && Encoding.ASCII.GetString(bytes, 257, 5) == "ustar");
            if (!isTar)
            {
                continue;
            }

            layers++;
            await using Stream layerStream = gzip ? new GZipStream(content, CompressionMode.Decompress) : content;
            using var layer = new TarReader(layerStream);
            while (await layer.GetNextEntryAsync() is { } entry)
            {
                if (entry.DataStream is null)
                {
                    continue;
                }

                var name = entry.Name.TrimStart('.', '/');
                if (new[] { "var/lib/ldap/", "var/lib/ldap-pki/", "ldap-client/", "etc/ldap/slapd.d/" }.Any(name.StartsWith)
                    && !Path.GetFileName(name).StartsWith(".wh.", StringComparison.Ordinal))
                {
                    findings.Add(name);
                }

                using var reader = new StreamReader(entry.DataStream, Encoding.Latin1);
                if (PrivateKey().IsMatch(await reader.ReadToEndAsync()))
                {
                    findings.Add($"private key: {name}");
                }
            }
        }

        return (layers, findings);
    }

    private async Task<string> ReadEntryUuidAsync()
    {
        var ldif = await this.First.ExecAsync(
            "openldap", "ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-LLL", "-b", this._userDn, "-s", "base", "entryUUID");
        return ldif.Split('\n').Single(line => line.StartsWith("entryUUID:", StringComparison.Ordinal));
    }

    private static Task<JsonElement> ConfigAsync(Dictionary<string, string?> environment, params string[] files) =>
        ConfigAsync(environment, files.Length == 0 ? ["-f", "docker-compose.yml"] : files, []);

    private static async Task<JsonElement> ConfigAsync(Dictionary<string, string?> environment, string[] files, params string[] extra)
    {
        var json = await Cli.RunAsync(
            "docker", ["compose", "--env-file", "/dev/null", .. files, "config", "--format", "json", .. extra], environment: environment);
        return JsonDocument.Parse(json).RootElement;
    }

    private Stack NewStack(string prefix)
    {
        var environment = Stack.Defaults();
        environment["AUTH_NET_PREFIX"] = prefix;
        foreach (var name in PortVariables)
        {
            environment[name] = Cli.NextPort().ToString();
        }

        var stack = new Stack($"ldap120-{Guid.NewGuid():N}"[..16], environment);
        this._stacks.Add(stack);
        return stack;
    }

    private sealed record Stack(string Project, Dictionary<string, string?> Environment)
    {
        /// <summary>清掉呼叫端 shell 可能帶入的埠號、網段與密碼變數。</summary>
        public static Dictionary<string, string?> Defaults() =>
            PortVariables.Append("AUTH_NET_PREFIX").Append("LDAP_SERVICE_PASSWORD").ToDictionary(n => n, _ => (string?)null);

        public Task<string> ComposeAsync(params string[] arguments) => this.ComposeWithInputAsync(null, arguments);

        public Task<string> ComposeWithInputAsync(string? input, params string[] arguments) => Cli.RunAsync(
            "docker",
            ["compose", "--env-file", "/dev/null", "-p", this.Project, "-f", "docker-compose.yml", .. arguments],
            input,
            this.Environment);

        public Task<string> ExecAsync(string service, params string[] command) =>
            this.ComposeAsync(["exec", "-T", service, .. command]);

        public async Task<List<JsonElement>> ServicesAsync() =>
            (await this.ComposeAsync("ps", "-a", "--format", "json"))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonDocument.Parse(line).RootElement)
                .ToList();

        public async Task<JsonElement> InspectAsync(string service)
        {
            var id = (await this.ComposeAsync("ps", "-q", service)).Trim();
            return JsonDocument.Parse(await Cli.RunAsync("docker", ["inspect", id])).RootElement[0];
        }
    }
}
