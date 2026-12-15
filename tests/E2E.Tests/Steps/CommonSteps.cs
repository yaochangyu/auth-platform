using E2E.Tests.Support;
using Reqnroll;

namespace E2E.Tests.Steps;

[Binding]
public sealed class CommonSteps(E2EWorld world)
{
    [Given("初始化 E2E 測試環境，三個服務共用同一個資料庫與同一個時鐘")]
    public void Given初始化() => world.Start();

    [Then(@"回應狀態碼應為 (\d+)")]
    public void Then狀態碼(int expected) =>
        Assert.True((int)world.LastResponse.StatusCode == expected, $"預期 {expected}，實際 {(int)world.LastResponse.StatusCode}：{world.LastBody}");

    [Then("回應不應包含 Location 標頭")]
    public void ThenNoLocation() => Assert.Null(world.LastResponse.Headers.Location);

    [Then("回應不應包含 access_token")]
    public void ThenNoAccessToken() => Assert.DoesNotContain("access_token", world.LastBody);

    [Then("回應應包含 access_token")]
    public void ThenHasAccessToken() => Assert.Contains("access_token", world.LastBody);

    [Then("回應應包含 access_token 與 id_token")]
    public void ThenHasAccessAndIdToken()
    {
        Assert.Contains("access_token", world.LastBody);
        Assert.Contains("id_token", world.LastBody);
    }

    [Then("回應的 error 應為 \"(.*)\"")]
    public void ThenError(string error) => Assert.Equal(error, world.Json().GetProperty("error").GetString());

    [When(@"時間經過 (\d+) 小時")]
    public void When時間經過(int hours) => world.Time.Advance(TimeSpan.FromHours(hours));
}
