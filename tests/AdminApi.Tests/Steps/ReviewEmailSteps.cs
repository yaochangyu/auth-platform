using AdminApi.Tests.Support;
using Microsoft.Extensions.Logging;
using Reqnroll;

namespace AdminApi.Tests.Steps;

[Binding]
public class ReviewEmailSteps(AdminApiTestBase testBase)
{
    private SilentQuitSmtpServer? _smtpServer;

    [Given("初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器收信後對 QUIT 保持靜默")]
    public void Given靜默Quit的Smtp伺服器()
    {
        this._smtpServer = new SilentQuitSmtpServer();
        testBase.Start(this._smtpServer.Port);
    }

    [Then("SMTP 伺服器應收到 (\\d+) 封信")]
    public void Then應收到信(int count) => Assert.Equal(count, this._smtpServer!.ReceivedMessageCount);

    [Then("應記錄通知信寄送成功至 \"([^\"]*)\"")]
    public void Then記錄寄送成功(string email) => Assert.Contains(
        testBase.Factory.Logs.Entries,
        entry => entry.Level == LogLevel.Information && entry.Message.Contains("寄送審核通知信至 " + email, StringComparison.Ordinal));

    [Then("不應有任何 Error 日誌")]
    public void Then沒有錯誤日誌() => Assert.DoesNotContain(testBase.Factory.Logs.Entries, entry => entry.Level >= LogLevel.Error);

    [AfterScenario]
    public void 關閉Smtp伺服器() => this._smtpServer?.Dispose();
}
