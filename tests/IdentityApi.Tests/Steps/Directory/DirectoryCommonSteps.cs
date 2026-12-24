using IdentityApi.Tests.Support.OpenLdap;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OpenLdap;

[Binding]
[Scope(Tag = "directory")]
public class DirectoryCommonSteps(DirectoryContext context)
{
    [Given("以自建映像啟動 OpenLDAP")]
    public Task GivenServer() => context.StartAsync();

    [Given("目錄中有一個密碼為 P1 的員工")]
    public void GivenEmployee() => context.Add("A");

    [Given("服務帳號已將該員工重設為臨時密碼")]
    public void GivenTemporaryPassword()
    {
        context.Me.Password = "Temp0rary!pw";
        context.ModifyAsService(context.Me.Dn, ("userPassword", context.Me.Password), ("pwdReset", "TRUE"));
    }

    [Given("該員工的密碼已超過有效期限")]
    public Task GivenExpired() => context.Server.AdminModifyAsync(
        $"dn: {context.Me.Dn}\nchangetype: modify\nreplace: pwdChangedTime\npwdChangedTime: {DateTime.UtcNow.AddDays(-200):yyyyMMddHHmmss}Z\n");

    [When("該員工以密碼 P1 bind")]
    public void WhenBindWithP1() => context.Attempt(() => context.Server.Bind(context.Me.Dn, DirectoryContext.P(1)).Dispose());

    [Then("bind 應成功")]
    [Then("操作應成功")]
    public void ThenSucceeded() => Assert.Null(context.Error);

    [Then("bind 應失敗")]
    public void ThenBindFailed() => Assert.Equal(49, context.ErrorCode);

    [Then("操作應以政策違反被拒")]
    public void ThenPolicyViolation() => Assert.Equal(19, context.ErrorCode);

    [Then(@"^(?:員工 A )?以密碼 P(\d) bind 應(成功|失敗)$")]
    public void ThenBindResult(int n, string expected) =>
        Assert.Equal(expected == "成功", context.CanBind(context.Me.Dn, DirectoryContext.P(n)));
}
