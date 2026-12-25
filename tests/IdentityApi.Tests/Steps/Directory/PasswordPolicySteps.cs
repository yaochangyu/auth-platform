using System.DirectoryServices.Protocols;
using System.Text;
using IdentityApi.Tests.Support.OpenLdap;
using LdapProbe;
using Reqnroll;
using static IdentityApi.Tests.Support.OpenLdap.DirectoryContext;

namespace IdentityApi.Tests.Steps.OpenLdap;

[Binding]
[Scope(Tag = "directory")]
public class PasswordPolicySteps(DirectoryContext context)
{
    private LdapConnection _me = null!;
    private string _changedTime = string.Empty;
    private string _multibyte = string.Empty;

    [Then("預設密碼政策應為:")]
    public async Task ThenDefaultPolicy(DataTable table)
    {
        foreach (var row in table.Rows)
        {
            var values = await context.Server.AdminReadAsync($"cn=default,ou=policies,{LdapServer.Base}", row["屬性"]);
            Assert.Equal(row["值"], Assert.Single(values));
        }
    }

    [When("該員工以臨時密碼 bind")]
    public void WhenBindTemporary() =>
        context.Attempt(() => this._me = context.Track(context.Server.Bind(context.Me.Dn, context.Me.Password)));

    [Then("在改密碼前，查詢自己的條目應以 insufficientAccessRights 被拒")]
    public void ThenQueryDenied()
    {
        context.Attempt(() => Read(this._me, context.Me.Dn, "uid"));
        Assert.Equal(50, context.ErrorCode);
    }

    [When("該員工在同一連線以 Password Modify 將密碼改為 P2")]
    public void WhenChangeOnSameConnection() => context.Attempt(() =>
    {
        Ldap.ChangePassword(this._me, context.Me.Password, P(2));
        context.Me.Password = P(2);
    });

    [Then("該員工的 pwdReset 應已清除")]
    [Then("該員工的 pwdReset 不應為 TRUE")]
    public async Task ThenResetCleared() =>
        Assert.DoesNotContain("TRUE", await context.Server.AdminReadAsync(context.Me.Dn, "pwdReset"));

    [Then("查詢自己的條目不應再以 insufficientAccessRights 被拒")]
    public void ThenQueryNotDenied()
    {
        context.Attempt(() => Read(this._me, context.Me.Dn, "uid"));
        Assert.NotEqual(50, context.ErrorCode);
    }

    [When("服務帳號只寫入該員工的 userPassword 為 P2")]
    public async Task WhenServiceWrites()
    {
        this._changedTime = Assert.Single(await context.Server.AdminReadAsync(context.Me.Dn, "pwdChangedTime"));
        context.ModifyAsService(context.Me.Dn, ("userPassword", P(2)));
    }

    [Then("該員工的 pwdChangedTime 應更新")]
    public async Task ThenChangedTimeUpdated() => Assert.True(string.CompareOrdinal(
        Assert.Single(await context.Server.AdminReadAsync(context.Me.Dn, "pwdChangedTime")), this._changedTime) > 0);

    [When("該員工將密碼改為缺少 (.*) 的 12 字密碼")]
    public void WhenMissingClass(string missing)
    {
        var password = missing switch
        {
            "大寫字母" => "abcdefg1!xyz",
            "小寫字母" => "ABCDEFG1!XYZ",
            "數字" => "Abcdefgh!xyz",
            "特殊符號" => "Abcdefgh1xyz",
            _ => throw new ArgumentOutOfRangeException(nameof(missing), missing, null),
        };
        Assert.Equal(12, password.Length);
        context.ChangeOwnPassword(context.Me, password);
    }

    [Then("操作應以密碼強度不足被拒")]
    public void ThenTooWeak()
    {
        Assert.Equal(19, context.ErrorCode);
        Assert.Equal(5, Ldap.PolicyError(((DirectoryOperationException)context.Error!).Response));
    }

    [Then("32 個 ASCII 標點逐一作為密碼中唯一的特殊符號時，改密碼都應成功")]
    public void ThenAllPunctuationCounts()
    {
        var punctuation = Enumerable.Range(0x21, 0x5E).Select(i => (char)i).Where(c => !char.IsAsciiLetterOrDigit(c)).ToList();
        Assert.Equal(32, punctuation.Count);
        foreach (var (c, i) in punctuation.Select((c, i) => (c, i)))
        {
            context.ChangeOwnPassword(context.Me, $"Abcdefg{i}x{c}y");
            Assert.True(context.Error is null, $"U+{(int)c:X4}：{context.Error?.Message}");
        }
    }

    [When("該員工將密碼改為只以 (.*) 充當特殊符號的密碼")]
    public void WhenNonPunctuation(string name)
    {
        var c = name switch
        {
            "半形空白" => ' ',
            "全形驚嘆號 U+FF01" => '\uFF01',
            "中文句號 U+3002" => '\u3002',
            "中文字" => '中',
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        context.ChangeOwnPassword(context.Me, $"Abcdefg1{c}xyz");
    }

    [When("^該員工將密碼改為符合四類字元的 (.*)$")]
    public void WhenLength(string kind)
    {
        var (password, bytes) = kind switch
        {
            "7 個 ASCII 字元" => ("Aa1!bcd", 7),
            "8 個 ASCII 字元" => ("Aa1!bcde", 8),
            "128 個字、其中 124 個為中文字" => ("Aa1!" + new string('中', 124), 376),
            "UTF-8 長度恰為 512 byte" => ("Aa1!a" + new string('中', 169), 512),
            "UTF-8 長度為 513 byte" => ("Aa1!aa" + new string('中', 169), 513),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        Assert.Equal(bytes, Encoding.UTF8.GetByteCount(password));
        context.ChangeOwnPassword(context.Me, password);
    }

    [Then("^結果應為 (接受|拒絕)$")]
    public void ThenAcceptOrReject(string result) => Assert.Equal(result == "接受" ? null : 19, context.ErrorCode);

    [When("該員工將密碼改為含中文與 ASCII 標點的密碼")]
    public void WhenMultibyte()
    {
        this._multibyte = "Abc1!密碼測試~{}";
        context.ChangeOwnPassword(context.Me, this._multibyte);
        Assert.Null(context.Error);
    }

    [Then("以同一字串 bind 應成功")]
    public void ThenSameStringBinds() => Assert.True(context.CanBind(context.Me.Dn, this._multibyte));

    [Given("該員工依序將密碼改為 P2、P3、P4、P5")]
    public void GivenHistory()
    {
        for (var n = 2; n <= 5; n++)
        {
            context.ChangeOwnPassword(context.Me, P(n));
            Assert.Null(context.Error);
        }
    }

    [When(@"^該員工將密碼改為 P(\d)$")]
    public void WhenChangeTo(int n) => context.ChangeOwnPassword(context.Me, P(n));

    [Given("服務帳號已將該員工的 pwdEndTime 設為過去時間")]
    public void GivenEnded() => context.ModifyAsService(context.Me.Dn, ("pwdEndTime", "20200101000000Z"));

    [When("服務帳號清除該員工的 pwdEndTime")]
    public void WhenClearEnd() => context.ModifyAsService(context.Me.Dn, ("pwdEndTime", null));

    [When("該員工以錯誤密碼 bind 100 次")]
    public void WhenWrong100()
    {
        for (var i = 0; i < 100; i++)
        {
            Assert.False(context.CanBind(context.Me.Dn, "wrong-password"));
        }
    }
}
