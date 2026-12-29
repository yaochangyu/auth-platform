using System.Text.Json;
using DeveloperApi.Tests.Support;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class CommonSteps(DeveloperApiTestBase testBase)
{
    [Given("初始化 Developer API 測試伺服器")]
    public void Given初始化測試伺服器() => testBase.Start();

    [AfterScenario]
    public Task 釋放測試伺服器() => testBase.StopAsync();

    [Then("回應狀態碼應為 (\\d+)")]
    public void Then回應狀態碼應為(int expected) => Assert.Equal(expected, (int)testBase.LastResponse!.StatusCode);

    [Then("回應應為 Problem Details")]
    public void Then回應應為ProblemDetails() =>
        Assert.Equal("application/problem+json", testBase.LastResponse!.Content.Headers.ContentType?.MediaType);

    [Then("回應的 Problem Details 應包含有效的 traceId")]
    public async Task ThenProblemDetails包含TraceId()
    {
        var body = await testBase.LastResponse!.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.True(
            doc.RootElement.TryGetProperty("traceId", out var traceIdProp) && !string.IsNullOrWhiteSpace(traceIdProp.GetString()),
            $"預期 ProblemDetails 包含非空 traceId，實際回應：{body}");
    }
}
