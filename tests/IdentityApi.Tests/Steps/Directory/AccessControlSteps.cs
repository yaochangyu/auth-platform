using System.DirectoryServices.Protocols;
using IdentityApi.Tests.Support.OpenLdap;
using Reqnroll;
using static IdentityApi.Tests.Support.OpenLdap.DirectoryContext;

namespace IdentityApi.Tests.Steps.OpenLdap;

[Binding]
[Scope(Tag = "directory")]
public class AccessControlSteps(DirectoryContext context)
{
    private const string Other = "B";

    private SearchResultEntry? _queried;
    private string _queriedAttribute = string.Empty;
    private Employee _created = null!;
    private int _exitCode;

    [Given("目錄中有員工 A 與員工 B")]
    public void GivenTwoEmployees()
    {
        context.Add("A");
        context.Add(Other);
    }

    [Given("員工 A 改過一次密碼")]
    [Given("員工 A 依序用過密碼 P1、P2")]
    public void GivenChangedOnce()
    {
        context.ChangeOwnPassword(context.Me, P(2));
        Assert.Null(context.Error);
    }

    [Given("員工 A 與員工 B 各改過一次密碼")]
    public void GivenBothChanged()
    {
        foreach (var employee in context.People.Values)
        {
            context.ChangeOwnPassword(employee, P(2));
            Assert.Null(context.Error);
        }
    }

    [When("服務帳號指定要求員工 A 的 (.*)")]
    public void WhenServiceQueries(string attribute)
    {
        this._queriedAttribute = attribute;
        using var service = context.Server.Service();
        this._queried = Read(service, context.Me.Dn, attribute);
    }

    [Then("以維運身分讀取員工 A 的 (.*) 應有值")]
    public async Task ThenAdminSeesValue(string attribute) =>
        Assert.NotEmpty(await context.Server.AdminReadAsync(context.Me.Dn, attribute));

    [Then("查詢結果不應包含該屬性的值")]
    public void ThenNoValue()
    {
        Assert.NotNull(this._queried);
        Assert.False(this._queried.Attributes.Contains(this._queriedAttribute));
    }

    [When("服務帳號新增一個帶臨時密碼與 pwdReset 的員工條目")]
    public void WhenServiceAdds() => context.Attempt(() => this._created = context.Add("new", mustChange: true));

    [Then("服務帳號應能讀到該條目的 entryUUID、pwdReset 與 pwdChangedTime")]
    public void ThenServiceReadsState()
    {
        using var service = context.Server.Service();
        var entry = Read(service, this._created.Dn, "entryUUID", "pwdReset", "pwdChangedTime")!;
        Assert.True(entry.Attributes.Contains("entryUUID"));
        Assert.True(entry.Attributes.Contains("pwdReset"));
        Assert.True(entry.Attributes.Contains("pwdChangedTime"));
    }

    [Then("服務帳號應能修改該條目的 mail、pwdReset、pwdEndTime 與 userPassword")]
    public void ThenServiceModifies()
    {
        context.ModifyAsService(this._created.Dn, ("mail", "new@1111.com.tw"));
        context.ModifyAsService(this._created.Dn, ("pwdReset", "TRUE"));
        context.ModifyAsService(this._created.Dn, ("pwdEndTime", "20990101000000Z"));
        context.ModifyAsService(this._created.Dn, ("userPassword", P(3)));
    }

    [Then("服務帳號應能列出 ou=people 的全部條目")]
    public async Task ThenServiceLists()
    {
        // 先取維運身分的清單：其他情境可能同時新增條目，服務帳號的結果只會更多。
        var ldif = await context.Server.ExecAsync(
            "ldapsearch", "-Q", "-Y", "EXTERNAL", "-H", "ldapi:///", "-LLL", "-o", "ldif-wrap=no", "-b", LdapServer.People, "-s", "one", "1.1");
        var all = ldif.Split('\n')
            .Where(line => line.StartsWith("dn: ", StringComparison.Ordinal))
            .Select(line => line[4..].Trim())
            .ToList();

        using var service = context.Server.Service();
        var response = (SearchResponse)service.SendRequest(
            new SearchRequest(LdapServer.People, "(objectClass=inetOrgPerson)", SearchScope.OneLevel, "uid"));
        var listed = response.Entries.Cast<SearchResultEntry>().Select(e => e.DistinguishedName).ToHashSet();

        Assert.Contains(this._created.Dn, all);
        Assert.Subset(listed, all.ToHashSet());
    }

    [Then("服務帳號應能刪除該條目")]
    public void ThenServiceDeletes()
    {
        using var service = context.Server.Service();
        service.SendRequest(new DeleteRequest(this._created.Dn));
    }

    [When("維運身分更換服務帳號的密碼")]
    public async Task WhenRotate()
    {
        context.Server.ServicePassword = "rotated-service-password";
        await context.Server.AdminModifyAsync(
            $"dn: {LdapServer.ServiceDn}\nchangetype: modify\nreplace: userPassword\nuserPassword: {context.Server.ServicePassword}\n");
    }

    [Then("服務帳號以新密碼應能讀取員工 A 的 entryUUID")]
    public void ThenRotatedServiceReads()
    {
        using var service = context.Server.Service();
        Assert.True(Read(service, context.Me.Dn, "entryUUID")!.Attributes.Contains("entryUUID"));
    }

    [Then("服務帳號適用的密碼政策應不會到期，也不要求首次變更")]
    public async Task ThenServicePolicy()
    {
        var policy = Assert.Single(await context.Server.AdminReadAsync(LdapServer.ServiceDn, "pwdPolicySubentry"));
        Assert.Equal("0", Assert.Single(await context.Server.AdminReadAsync(policy, "pwdMaxAge")));
        Assert.Equal("FALSE", Assert.Single(await context.Server.AdminReadAsync(policy, "pwdMustChange")));
        Assert.Empty(await context.Server.AdminReadAsync(LdapServer.ServiceDn, "pwdReset"));
    }

    [When("服務帳號以 (.*) 將員工 A 的密碼設為 (.*)")]
    public void WhenServiceSets(string mode, string password)
    {
        var next = password == "P1" ? P(1) : "weakpassword";
        context.Attempt(() =>
        {
            if (mode.StartsWith("重設", StringComparison.Ordinal))
            {
                context.ModifyAsService(context.Me.Dn, ("userPassword", next), ("pwdReset", "TRUE"));
            }
            else
            {
                context.ModifyAsService(context.Me.Dn, ("userPassword", next));
            }
        });
    }

    [When("服務帳號將員工 A 重設為一組符合政策的臨時密碼")]
    public void WhenServiceResets() =>
        context.ModifyAsService(context.Me.Dn, ("userPassword", "Temp0rary!pw"), ("pwdReset", "TRUE"));

    [Then("員工 A 的 pwdReset 應為 TRUE")]
    public async Task ThenResetTrue() =>
        Assert.Equal("TRUE", Assert.Single(await context.Server.AdminReadAsync(context.Me.Dn, "pwdReset")));

    [Then("以維運身分讀取的 userPassword 不應是明文")]
    public async Task ThenHashed() =>
        Assert.StartsWith("{SSHA}", Assert.Single(await context.Server.AdminReadAsync(context.Me.Dn, "userPassword")));

    [When("服務帳號只寫入員工 A 的 userPassword")]
    public void WhenServiceWritesPassword() => context.ModifyAsService(context.Me.Dn, ("userPassword", P(3)));

    [Then("員工 A 的 pwdReset 不應為 TRUE")]
    public async Task ThenResetNotTrue() =>
        Assert.DoesNotContain("TRUE", await context.Server.AdminReadAsync(context.Me.Dn, "pwdReset"));

    [Then("員工 A 應能以本人身分改自己的密碼")]
    public void ThenSelfChange()
    {
        context.ChangeOwnPassword(context.Me, P(3));
        Assert.Null(context.Error);
        Assert.True(context.CanBind(context.Me.Dn, P(3)));
    }

    [Then("員工 A 改員工 B 的密碼應被拒")]
    public void ThenCannotChangeOther()
    {
        using var me = context.Server.Bind(context.Me.Dn, context.Me.Password);
        context.Attempt(() => Modify(me, context.People[Other].Dn, ("userPassword", P(4))));
        Assert.Equal(50, context.ErrorCode);
        Assert.True(context.CanBind(context.People[Other].Dn, context.People[Other].Password));
    }

    [Then("以維運身分讀取員工 A 與員工 B 的 userPassword 與 pwdHistory 應有值")]
    public async Task ThenAdminSeesSecrets()
    {
        foreach (var employee in context.People.Values)
        {
            Assert.NotEmpty(await context.Server.AdminReadAsync(employee.Dn, "userPassword"));
            Assert.NotEmpty(await context.Server.AdminReadAsync(employee.Dn, "pwdHistory"));
        }
    }

    [Then("員工 A 讀取自己或員工 B 的 userPassword 與 pwdHistory 應取不到值")]
    public void ThenCannotReadSecrets()
    {
        using var me = context.Server.Bind(context.Me.Dn, context.Me.Password);
        foreach (var employee in context.People.Values)
        {
            SearchResultEntry? entry = null;
            context.Attempt(() => entry = Read(me, employee.Dn, "userPassword", "pwdHistory"));
            Assert.True(context.Error is null || context.ErrorCode is 32 or 50, context.Error?.Message);
            Assert.False(entry?.Attributes.Contains("userPassword") ?? false);
            Assert.False(entry?.Attributes.Contains("pwdHistory") ?? false);
        }
    }

    [Then("員工 A 修改自己的 pwdReset 或 pwdEndTime 應被拒")]
    public void ThenCannotModifyState()
    {
        using var me = context.Server.Bind(context.Me.Dn, context.Me.Password);
        foreach (var change in new[] { ("pwdReset", "TRUE"), ("pwdEndTime", "20990101000000Z") })
        {
            context.Attempt(() => Modify(me, context.Me.Dn, change));
            Assert.Equal(50, context.ErrorCode);
        }
    }

    [When("服務帳號嘗試 (.*)")]
    public void WhenServiceOversteps(string operation)
    {
        using var service = context.Server.Service();
        var policy = $"cn=default,ou=policies,{LdapServer.Base}";
        var servicePolicy = $"cn=services,ou=policies,{LdapServer.Base}";
        context.Attempt(() =>
        {
            switch (operation)
            {
                case "修改密碼政策條目":
                    Modify(service, policy, ("pwdMinLength", "1"));
                    break;
                case "在 ou=services 新增條目":
                    service.SendRequest(new AddRequest(
                        $"cn=intruder,ou=services,{LdapServer.Base}", new DirectoryAttribute("objectClass", "organizationalRole")));
                    break;
                case "讀取 cn=config":
                    // 沒有權限時可能是錯誤碼，也可能是查不到任何條目。
                    if (Read(service, "cn=config", "cn") is null)
                    {
                        throw new LdapException(32);
                    }

                    break;
                case "修改自己的密碼政策指派屬性":
                    Modify(service, LdapServer.ServiceDn, ("pwdPolicySubentry", policy));
                    break;
                case "將員工 A 的 pwdPolicySubentry 指向其他政策":
                    Modify(service, context.Me.Dn, ("pwdPolicySubentry", servicePolicy));
                    break;
                case "新增員工條目時帶入 pwdPolicySubentry":
                    var uid = Guid.NewGuid().ToString();
                    service.SendRequest(new AddRequest(
                        $"uid={uid},{LdapServer.People}",
                        new DirectoryAttribute("objectClass", "inetOrgPerson"),
                        new DirectoryAttribute("uid", uid),
                        new DirectoryAttribute("cn", "x"),
                        new DirectoryAttribute("sn", "x"),
                        new DirectoryAttribute("userPassword", "weak"),
                        new DirectoryAttribute("pwdPolicySubentry", servicePolicy)));
                    break;
                case "修改自己的 userPassword":
                    Modify(service, LdapServer.ServiceDn, ("userPassword", P(5)));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
            }
        });
    }

    [Then("操作應被拒")]
    public void ThenRejected() => Assert.True(context.ErrorCode is 50 or 32, $"{context.ErrorCode} {context.Error?.Message}");

    [When("在容器內經 ldapi 以員工 A 的正確密碼做 simple bind")]
    public async Task WhenLowSsfBind() => this._exitCode = (await Cli.TryRunAsync(
        "docker",
        ["exec", context.Server.Id, "ldapwhoami", "-x", "-H", "ldapi:///", "-D", context.Me.Dn, "-w", context.Me.Password])).ExitCode;

    [Then("應以 confidentialityRequired 被拒")]
    public void ThenConfidentialityRequired() => Assert.Equal(13, this._exitCode);

    [Given("目錄中另有 501 個員工條目")]
    public Task GivenMany() => context.Server.AdminModifyAsync(string.Concat(Enumerable.Range(0, 501).Select(i =>
        $"dn: uid=many{i},{LdapServer.People}\nchangetype: add\nobjectClass: inetOrgPerson\nuid: many{i}\ncn: m\nsn: m\n\n")));

    [Then("服務帳號一次查詢應列出超過 500 筆")]
    public void ThenListsBeyondDefaultLimit()
    {
        using var service = context.Server.Service();
        var response = (SearchResponse)service.SendRequest(
            new SearchRequest(LdapServer.People, "(objectClass=inetOrgPerson)", SearchScope.OneLevel, "uid"));
        Assert.True(response.Entries.Count > 500, $"{response.Entries.Count}");
    }

    [When("以 (.*) 存取目錄")]
    public void WhenAccess(string how)
    {
        using var connection = context.Server.Connect();
        context.Attempt(() =>
        {
            switch (how)
            {
                case "無 DN、無密碼的 simple bind":
                    connection.AuthType = AuthType.Anonymous;
                    connection.Bind();
                    break;
                case "員工 A 的 DN、空密碼的 simple bind":
                    LdapProbe.Ldap.Bind(connection, context.Me.Dn, string.Empty);
                    break;
                case "服務帳號的 DN、空密碼的 simple bind":
                    LdapProbe.Ldap.Bind(connection, LdapServer.ServiceDn, string.Empty);
                    break;
                case "未 bind 直接查詢":
                    Read(connection, string.Empty, "namingContexts");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(how), how, null);
            }
        });
    }

    [Then("存取應被拒")]
    public void ThenAccessDenied()
    {
        Assert.NotNull(context.Error);
        Assert.NotEqual(81, context.ErrorCode);
    }
}
