using IdentityApi.Domain;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 主機時鐘回撥下的退避（#208）。
public partial class IdentityEditSteps
{
    // AdjustTime 只改現在時間、不觸發計時器，等同主機校時。
    [When("^主機時鐘回撥 (\\d+) 秒$")]
    public void When時鐘回撥(int seconds) =>
        testBase.TimeProvider.AdjustTime(testBase.TimeProvider.GetUtcNow() - TimeSpan.FromSeconds(seconds));

    [When("^主機時鐘回撥 (\\d+) 毫秒$")]
    public void When時鐘回撥毫秒(int milliseconds) =>
        testBase.TimeProvider.AdjustTime(testBase.TimeProvider.GetUtcNow() - TimeSpan.FromMilliseconds(milliseconds));

    [Given("^\"([^\"]*)\" 已連續失敗 (\\d+) 次$")]
    public Task Given密碼連續失敗(string email, int times) =>
        this.FailRepeatedlyAsync(times, 401, () => this.PostLoginAsync(email, WrongPassword));

    // 票證只有 5 分鐘：每次失敗前重新走第一步取得票證。
    [Given("^會員 \"([^\"]*)\" 第二因子已連續失敗 (\\d+) 次$")]
    public Task Given第二因子連續失敗(string email, int times) =>
        this.FailRepeatedlyAsync(times, 400, async () =>
        {
            await this.LoginFirstStepAsync(email, this.A(email), "P@ssw0rd2026!", null, null);
            Assert.Equal(202, (int)testBase.LastResponse!.StatusCode);
            await this.CompleteLoginAsync(this._challengeByEmail[email], "000000", null);
        });

    [Given("^會員 \"([^\"]*)\" 重新輸入密碼已連續失敗 (\\d+) 次$")]
    public Task Given重新輸入連續失敗(string email, int times) =>
        this.FailRepeatedlyAsync(times, 401, () => this.CallReentryAsync(email, "登出所有裝置", WrongPassword));

    // 兩次之間推進到可再試，最後一次之後時鐘停在失敗當下。
    private async Task FailRepeatedlyAsync(int times, int status, Func<Task> attempt)
    {
        for (var i = 1; i <= times; i++)
        {
            testBase.TimeProvider.Advance(LoginBackoffPolicy.Delay(i - 1));
            await attempt();
            Assert.Equal(status, (int)testBase.LastResponse!.StatusCode);
        }
    }
}
