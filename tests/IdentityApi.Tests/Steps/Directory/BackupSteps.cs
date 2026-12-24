using IdentityApi.Tests.Support.OpenLdap;
using Reqnroll;
using static IdentityApi.Tests.Support.OpenLdap.DirectoryContext;

namespace IdentityApi.Tests.Steps.OpenLdap;

[Binding]
[Scope(Tag = "directory")]
public class BackupSteps(DirectoryContext context)
{
    private static readonly string[] Attributes = ["entryUUID", "pwdChangedTime", "pwdReset"];

    private readonly Dictionary<string, string> _before = [];
    private readonly string _volume = $"ldap120-restore-{Guid.NewGuid():N}";
    private string _ldif = string.Empty;
    private LdapServer? _restored;

    [Given("目錄中有一個改過密碼的員工與一個持臨時密碼的員工")]
    public void GivenTwo()
    {
        var changed = context.Add("A");
        context.ChangeOwnPassword(changed, P(2));
        Assert.Null(context.Error);
        context.Add("T", mustChange: true);
    }

    [When("以 slapcat 匯出目錄")]
    public async Task WhenExport()
    {
        foreach (var employee in context.People.Values)
        {
            this._before[employee.Dn] = await this.StateAsync(context.Server, employee.Dn);
        }

        this._ldif = await context.Server.ExecAsync("slapcat", "-n", "1");
    }

    [When("在全新的 volume 上還原該匯出檔")]
    public async Task WhenRestore()
    {
        await Cli.RunAsync("docker", ["volume", "create", this._volume]);
        await Cli.RunAsync(
            "docker",
            ["run", "--rm", "-i", "-v", $"{this._volume}:/var/lib/ldap", LdapServer.Image, "restore", "/dev/stdin"],
            this._ldif);
        this._restored = await LdapServer.StartAsync(this._volume);
        Assert.NotEqual(context.Server.Id, this._restored.Id);
    }

    [Then("兩個條目的 entryUUID、pwdChangedTime 與 pwdReset 應與匯出前相同")]
    public async Task ThenSameState()
    {
        Assert.Equal(2, this._before.Count);
        foreach (var (dn, state) in this._before)
        {
            Assert.Equal(state, await this.StateAsync(this._restored!, dn));
        }
    }

    [Then("兩人都能以原密碼 bind")]
    public void ThenBothBind() => Assert.All(
        context.People.Values,
        employee => this._restored!.Bind(employee.Dn, employee.Password).Dispose());

    [Then("改過密碼的員工改回舊密碼仍應被擋")]
    public void ThenHistoryKept()
    {
        using var me = this._restored!.Bind(context.Me.Dn, context.Me.Password);
        context.Attempt(() => LdapProbe.Ldap.ChangePassword(me, context.Me.Password, P(1)));
        Assert.Equal(19, context.ErrorCode);
    }

    [Given("一個首次載入中斷、只有部分條目的資料 volume")]
    public Task GivenInterruptedInit() => this.PartialVolumeAsync("init");

    [Given("一個還原中斷、只有部分條目的資料 volume")]
    public Task GivenInterruptedRestore() => this.PartialVolumeAsync("restore");

    [When("以該 volume 啟動 openldap")]
    public async Task WhenStartOnVolume() => this._restored = await LdapServer.StartAsync(this._volume);

    [Then("服務帳號應能 bind")]
    public void ThenServiceBinds() => this._restored!.Service().Dispose();

    [Then("以該 volume 啟動 openldap 應失敗並提示重做還原")]
    public async Task ThenRefuses()
    {
        var name = $"{this._volume}-start";
        try
        {
            var result = await Cli.TryRunAsync(
                "docker",
                ["run", "--rm", "--name", name, "-v", $"{this._volume}:/var/lib/ldap", LdapServer.Image],
                timeout: TimeSpan.FromSeconds(60));
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("重做還原", result.Error);
        }
        finally
        {
            await Cli.TryRunAsync("docker", ["rm", "-f", name]);
        }
    }

    // 模擬 slapadd 被 SIGKILL：只有根條目，且中斷標記還在。
    private async Task PartialVolumeAsync(string stage)
    {
        await LdapServer.BuildImageAsync();
        await Cli.RunAsync("docker", ["volume", "create", this._volume]);
        await Cli.RunAsync(
            "docker",
            ["run", "--rm", "-i", "-v", $"{this._volume}:/var/lib/ldap", LdapServer.Image, "restore", "/dev/stdin"],
            $"dn: {LdapServer.Base}\nobjectClass: dcObject\nobjectClass: organization\ndc: auth\no: auth-platform\n");
        await Cli.RunAsync(
            "docker",
            ["run", "--rm", "-v", $"{this._volume}:/data", "--entrypoint", "sh", LdapServer.Image, "-c", $"echo {stage} >/data/.loading"]);
    }

    [AfterScenario]
    public async Task CleanUpAsync()
    {
        if (this._restored is not null)
        {
            await this._restored.DisposeAsync();
        }

        await Cli.RunAsync("docker", ["volume", "rm", "-f", this._volume]);
    }

    private async Task<string> StateAsync(LdapServer server, string dn)
    {
        var values = new List<string>();
        foreach (var attribute in Attributes)
        {
            values.Add($"{attribute}={string.Join(',', await server.AdminReadAsync(dn, attribute))}");
        }

        return string.Join(';', values);
    }
}
