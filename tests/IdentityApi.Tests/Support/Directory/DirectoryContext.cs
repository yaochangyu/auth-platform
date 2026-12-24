using System.DirectoryServices.Protocols;
using LdapProbe;
using Reqnroll;

namespace IdentityApi.Tests.Support.OpenLdap;

public sealed class Employee
{
    public string Uid { get; } = Guid.NewGuid().ToString();

    public string Dn => $"uid={this.Uid},{LdapServer.People}";

    public string Password { get; set; } = DirectoryContext.P(1);
}

/// <summary>一個 Directory 情境的狀態。標 @isolated 的情境用獨立容器，其餘共用一個（各自建立新的 uid）。</summary>
[Binding]
public sealed class DirectoryContext(ScenarioContext scenario)
{
    private readonly List<IDisposable> _connections = [];
    private LdapServer? _server;
    private bool _owned;

    public LdapServer Server => this._server!;

    public Dictionary<string, Employee> People { get; } = [];

    /// <summary>情境中的「該員工」／「員工 A」。</summary>
    public Employee Me => this.People["A"];

    public Exception? Error { get; set; }

    /// <summary>超過呼叫端期限後仍卡在 libldap 的呼叫。</summary>
    public Task? Pending { get; set; }

    public int? ErrorCode => this.Error is null ? null : Ldap.ResultCode(this.Error);

    /// <summary>規格的 P1～P5：互不相同且符合強度規則。</summary>
    public static string P(int n) => $"Passw0rd!P{n}";

    public async Task StartAsync()
    {
        if (this._server is not null)
        {
            return;
        }

        this._owned = scenario.ScenarioInfo.Tags.Contains("isolated");
        this._server = this._owned ? await LdapServer.StartAsync() : await LdapServer.Shared;
    }

    public void Use(LdapServer server)
    {
        this._server = server;
        this._owned = true;
    }

    /// <summary>由服務帳號經 LDAPS 建立員工條目。</summary>
    public Employee Add(string name, bool mustChange = false)
    {
        var employee = new Employee();
        using var service = this.Server.Service();
        var request = new AddRequest(
            employee.Dn,
            new DirectoryAttribute("objectClass", "inetOrgPerson"),
            new DirectoryAttribute("uid", employee.Uid),
            new DirectoryAttribute("cn", name),
            new DirectoryAttribute("sn", name),
            new DirectoryAttribute("userPassword", employee.Password));
        if (mustChange)
        {
            request.Attributes.Add(new DirectoryAttribute("pwdReset", "TRUE"));
        }

        service.SendRequest(request);
        this.People[name] = employee;
        return employee;
    }

    public T Track<T>(T connection)
        where T : IDisposable
    {
        this._connections.Add(connection);
        return connection;
    }

    /// <summary>執行一個 LDAP 操作並記下失敗原因。</summary>
    public void Attempt(Action action)
    {
        this.Error = null;
        try
        {
            action();
        }
        catch (Exception exception) when (exception is LdapException or DirectoryOperationException)
        {
            this.Error = exception;
        }
    }

    public bool CanBind(string dn, string password)
    {
        try
        {
            using var connection = this.Server.Bind(dn, password);
            return true;
        }
        catch (LdapException exception) when (exception.ErrorCode == 49)
        {
            return false;
        }
    }

    /// <summary>本人 bind 後以 Password Modify 改密碼（附密碼政策控制項）。</summary>
    public void ChangeOwnPassword(Employee employee, string next) =>
        this.Attempt(() =>
        {
            using var connection = this.Server.Bind(employee.Dn, employee.Password);
            Ldap.ChangePassword(connection, employee.Password, next, policyControl: true);
            employee.Password = next;
        });

    public void ModifyAsService(string dn, params (string Attribute, string? Value)[] changes)
    {
        using var service = this.Server.Service();
        Modify(service, dn, changes);
    }

    public static void Modify(LdapConnection connection, string dn, params (string Attribute, string? Value)[] changes)
    {
        var request = new ModifyRequest { DistinguishedName = dn };
        foreach (var (attribute, value) in changes)
        {
            var modification = new DirectoryAttributeModification
            {
                Name = attribute,
                Operation = value is null ? DirectoryAttributeOperation.Delete : DirectoryAttributeOperation.Replace,
            };
            if (value is not null)
            {
                modification.Add(value);
            }

            request.Modifications.Add(modification);
        }

        connection.SendRequest(request);
    }

    public static SearchResultEntry? Read(LdapConnection connection, string dn, params string[] attributes)
    {
        var response = (SearchResponse)connection.SendRequest(
            new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, attributes));
        return response.Entries.Count == 0 ? null : response.Entries[0];
    }

    [AfterScenario("directory")]
    public async Task CleanUpAsync()
    {
        // 先移除容器讓卡住的呼叫返回，才可安全釋放連線。
        if (this._owned)
        {
            await this.Server.DisposeAsync();
        }

        if (this.Pending is { } pending)
        {
            await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(30)));
            if (!pending.IsCompleted)
            {
                return;
            }
        }

        this._connections.ForEach(connection => connection.Dispose());
    }
}
