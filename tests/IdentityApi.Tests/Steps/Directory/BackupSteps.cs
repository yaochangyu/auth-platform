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

    [AfterScenario]
    public async Task CleanUpAsync()
    {
        if (this._restored is not null)
        {
            await this._restored.DisposeAsync();
            await Cli.RunAsync("docker", ["volume", "rm", "-f", this._volume]);
        }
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
