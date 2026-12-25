using System.Diagnostics;
using System.DirectoryServices.Protocols;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using IdentityApi.Tests.Support.OpenLdap;
using LdapProbe;
using Reqnroll;
using static IdentityApi.Tests.Support.OpenLdap.DirectoryContext;

namespace IdentityApi.Tests.Steps.OpenLdap;

[Binding]
[Scope(Tag = "directory")]
public class DotNetClientSteps(DirectoryContext context, IReqnrollOutputHelper output)
{
    private int _timeoutSeconds;
    private long _elapsed;
    private int? _code;
    private string _next = string.Empty;
    private LdapConnection _bound = null!;
    private (bool Right, bool Wrong)[] _concurrent = [];

    [When("以信任自建 CA 的客戶端經 LDAPS bind")]
    public void WhenTrusted() => context.Attempt(() => context.Server.Bind(context.Me.Dn, context.Me.Password).Dispose());

    [When("客戶端在 (.*) 下經 LDAPS bind")]
    public void WhenBadCertificate(string situation)
    {
        var (host, caDirectory) = situation switch
        {
            "不信任簽發伺服器憑證的 CA" => ("127.0.0.1", OtherCaDirectory()),
            // 憑證 SAN 只有 openldap、127.0.0.1。
            "連線主機名與憑證不符" => ("127.0.0.2", context.Server.CaDirectory),
            _ => throw new ArgumentOutOfRangeException(nameof(situation), situation, null),
        };
        // 連不上也是 81：先確認 TCP 通，失敗才能歸因於憑證。
        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            tcp.Connect(host, context.Server.Port);
        }

        context.Attempt(() =>
        {
            using var connection = Ldap.Connect(host, context.Server.Port, caDirectory);
            Ldap.Bind(connection, context.Me.Dn, context.Me.Password);
        });
    }

    [Then("連線應失敗")]
    public void ThenConnectFailed() => Assert.NotNull(context.Error);

    [Then("失敗原因應可與密碼錯誤分辨")]
    public void ThenNotCredentialError() => Assert.Equal(81, context.ErrorCode);

    [When("客戶端不經 TLS 以正確密碼 bind")]
    public void WhenPlain() => context.Attempt(() =>
    {
        using var connection = Ldap.Connect("127.0.0.1", context.Server.Port, tls: false);
        Ldap.Bind(connection, context.Me.Dn, context.Me.Password);
    });

    [Then("應無法連線或回 confidentialityRequired，不可是 invalidCredentials")]
    public void ThenPlainRejected()
    {
        Assert.NotNull(context.Error);
        Assert.True(context.ErrorCode is 81 or 13 or null, $"{context.ErrorCode} {context.Error.Message}");
    }

    [When("客戶端以該員工身分 bind 後送出 Password Modify，新密碼含 ASCII 標點與中文字")]
    public void WhenExop()
    {
        this._next = "Next1!新密碼{~}";
        context.ChangeOwnPassword(context.Me, this._next);
    }

    [Then("以新密碼 bind 應成功")]
    public void ThenNewBinds() => Assert.True(context.CanBind(context.Me.Dn, this._next));

    [When("客戶端送出的 Password Modify 目前密碼不正確")]
    public void WhenWrongCurrent()
    {
        using var me = context.Server.Bind(context.Me.Dn, context.Me.Password);
        context.Attempt(() => Ldap.ChangePassword(me, "Wrong0ld!pw", P(2)));
    }

    [Then("客戶端取得的 result code 應為 (.*)")]
    public void ThenResultCode(string name) => Assert.Equal((int)Enum.Parse<LdapResult>(name), context.ErrorCode);

    [When("發生 (.*)")]
    public void WhenFailure(string situation)
    {
        switch (situation)
        {
            case "密碼錯誤的 bind":
                context.Attempt(() => context.Server.Bind(context.Me.Dn, "wrong-password").Dispose());
                break;
            case "改成強度不足的密碼":
                context.ChangeOwnPassword(context.Me, "weakpassword");
                break;
            case "改成用過的密碼":
                context.ChangeOwnPassword(context.Me, P(2));
                Assert.Null(context.Error);
                context.ChangeOwnPassword(context.Me, P(1));
                break;
            case "改成目前的密碼":
                context.ChangeOwnPassword(context.Me, context.Me.Password);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(situation), situation, null);
        }
    }

    [Then("錯誤訊息應能辨識為 (.*)")]
    public void ThenMessage(string reason)
    {
        var message = context.Error!.Message + " " + (context.Error as DirectoryOperationException)?.Response?.ErrorMessage;
        output.WriteLine(message);
        var expected = reason switch
        {
            "憑證錯誤" => new[] { "credential" },
            "強度不足" => ["strength check"],
            "沿用舊密碼" => ["history of old passwords", "not being changed from existing value"],
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
        };
        Assert.True(expected.Any(text => message.Contains(text, StringComparison.OrdinalIgnoreCase)), message);
    }

    [Given("LDAP 逾時設定為 3 秒")]
    public void GivenTimeout() => this._timeoutSeconds = 3;

    [Given("openldap 停止回應但連接埠仍可連上")]
    public async Task GivenPaused()
    {
        // 停擺前同一工具要能成功，否則之後的失敗可能只是 CA 或密碼設錯。
        await this.WhenProbeBind();
        Assert.Equal(0, this._code);

        await context.Server.PauseAsync();
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync("127.0.0.1", context.Server.Port);
    }

    [Given("openldap 已停止")]
    public Task GivenStopped() => context.Server.StopAsync();

    // libldap 的 LDAPNETWORK_TIMEOUT 必須在行程啟動前設定，所以以子行程執行驗證工具。
    [When("客戶端嘗試 bind")]
    public async Task WhenProbeBind()
    {
        var result = await Cli.TryRunAsync(
            "dotnet",
            [
                Path.Combine(AppContext.BaseDirectory, "LdapProbe.dll"), "bind", "127.0.0.1",
                context.Server.Port.ToString(), context.Me.Dn, context.Me.Password,
            ],
            environment: new Dictionary<string, string?>
            {
                ["LDAPTLS_CACERT"] = context.Server.CaFile,
                ["LDAPNETWORK_TIMEOUT"] = this._timeoutSeconds > 0 ? this._timeoutSeconds.ToString() : null,
            },
            timeout: TimeSpan.FromSeconds(60));
        Assert.True(result.ExitCode == 0, result.Error);
        var parts = result.Output.Split(' ');
        this._code = int.Parse(parts[0]);
        this._elapsed = long.Parse(parts[1]);
        output.WriteLine($"result code {this._code}，{this._elapsed} ms");
    }

    [Given("客戶端已 bind 成功")]
    public void GivenBound() => this._bound = context.Track(context.Server.Bind(context.Me.Dn, context.Me.Password));

    [When("openldap 停止回應後客戶端以自訂期限送出查詢")]
    public async Task WhenQueryAfterPause()
    {
        await context.Server.PauseAsync();
        var watch = Stopwatch.StartNew();
        var send = Ldap.SendWithDeadlineAsync(
            this._bound,
            new SearchRequest(context.Me.Dn, "(objectClass=*)", SearchScope.Base, "uid"),
            TimeSpan.FromSeconds(this._timeoutSeconds),
            out var pending);
        context.Pending = pending;
        await Assert.ThrowsAsync<TimeoutException>(() => send);
        this._elapsed = watch.ElapsedMilliseconds;
        this._code = null;
        output.WriteLine($"呼叫端期限 {this._elapsed} ms");
    }

    [Then("操作應在 5 秒內以目錄無法使用失敗")]
    public void ThenTimedOut()
    {
        // 81＝連不上（含連線、TLS 階段逾時）；null＝呼叫端期限到。
        Assert.True(this._code is 81 or null, $"result code {this._code}");
        // 下限排除立即失敗（例如設定錯誤）。
        Assert.InRange(this._elapsed, 2500, 5000);
    }

    [Then("失敗原因應為目錄無法使用")]
    public void ThenUnavailable() => Assert.Equal(81, this._code);

    [Given("目錄中有 20 個密碼各不相同的員工")]
    public void GivenTwenty()
    {
        for (var i = 0; i < 20; i++)
        {
            var employee = context.Add($"c{i}");
            context.ModifyAsService(employee.Dn, ("userPassword", employee.Password = $"Passw0rd!c{i}"));
        }
    }

    [When("同時以各自的正確密碼與錯誤密碼各 bind 一次")]
    public async Task WhenConcurrent() => this._concurrent = await Task.WhenAll(context.People
        .Where(p => p.Key.StartsWith('c'))
        .Select(p => p.Value)
        .Select(async employee =>
        {
            var right = Task.Run(() => context.CanBind(employee.Dn, employee.Password));
            var wrong = Task.Run(() => context.CanBind(employee.Dn, employee.Password + "x"));
            return (await right, await wrong);
        }));

    [Then("所有正確密碼的 bind 應成功")]
    public void ThenRightSucceed()
    {
        Assert.Equal(20, this._concurrent.Length);
        Assert.All(this._concurrent, r => Assert.True(r.Right));
    }

    [Then("所有錯誤密碼的 bind 應失敗")]
    public void ThenWrongFail() => Assert.All(this._concurrent, r => Assert.False(r.Wrong));

    [When("該員工以臨時密碼 bind 成功")]
    public void WhenBindTemporary() => context.Server.Bind(context.Me.Dn, context.Me.Password).Dispose();

    [Then("服務帳號讀取屬性即可得知 pwdReset 為 TRUE 與 pwdChangedTime")]
    public void ThenStateByAttributes()
    {
        using var service = context.Server.Service();
        var entry = Read(service, context.Me.Dn, "pwdReset", "pwdChangedTime")!;
        Assert.Equal("TRUE", entry.Attributes["pwdReset"][0]);
        Assert.True(entry.Attributes.Contains("pwdChangedTime"));
    }

    [When("客戶端附上密碼政策要求控制項，將密碼改成 (.*)")]
    public void WhenChangeWithControl(string kind)
    {
        if (kind == "用過的密碼")
        {
            context.ChangeOwnPassword(context.Me, P(2));
            Assert.Null(context.Error);
        }

        context.ChangeOwnPassword(context.Me, kind switch
        {
            "強度不足者" => "weakpassword",
            "目前的密碼" => context.Me.Password,
            "用過的密碼" => P(1),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        });
    }

    [Then(@"回應控制項的錯誤碼應為 (\w+) \((\d+)\)")]
    public void ThenControlError(string name, int code)
    {
        var response = ((DirectoryOperationException)context.Error!).Response;
        output.WriteLine($"{name}: {Ldap.PolicyError(response)}");
        Assert.Equal(code, Ldap.PolicyError(response));
    }

    private static string OtherCaDirectory()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=other CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var directory = Directory.CreateTempSubdirectory("ldap-other-ca-").FullName;
        File.WriteAllText(Path.Combine(directory, "ca.crt"), certificate.ExportCertificatePem());
        return directory;
    }

    private enum LdapResult
    {
        constraintViolation = 19,
        invalidCredentials = 49,
        unwillingToPerform = 53,
    }
}
