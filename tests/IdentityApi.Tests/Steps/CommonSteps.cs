using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class CommonSteps(PostgreSqlTestBase testBase, AuthServerTestBase oauthTestBase, ScenarioContext scenarioContext)
{
    [Given("初始化測試伺服器")]
    public Task Given初始化測試伺服器()
    {
        return testBase.StartAsync();
    }

    [AfterScenario]
    public Task 釋放測試伺服器()
    {
        return testBase.StopAsync();
    }

    [Then("回應狀態碼應為 (\\d+)")]
    public void Then回應狀態碼應為(int expectedStatusCode)
    {
        // 會員中心與授權端點的情境各用自己的測試伺服器（ADR 0013），狀態碼取有回應的那一個。
        var response = testBase.LastResponse ?? oauthTestBase.LastResponse;
        Assert.NotNull(response);
        var actual = (int)response!.StatusCode;
        if (actual != expectedStatusCode)
        {
            // 失敗時附上回應內容，才能在偶發失敗時看出原因。
            Assert.Fail($"預期 {expectedStatusCode}，實際 {actual}：{response.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
        }
    }

    [Then("回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details")]
    public void Then回應內容應為符合Rfc7807的驗證錯誤ProblemDetails()
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.False(string.IsNullOrWhiteSpace(testBase.LastProblemDetails!.Type));
        Assert.False(string.IsNullOrWhiteSpace(testBase.LastProblemDetails.Title));
        Assert.Equal((int)testBase.LastResponse!.StatusCode, testBase.LastProblemDetails.Status);
    }

    [Then("回應內容應為符合 RFC 7807 的 Problem Details 錯誤")]
    public void Then回應內容應為符合Rfc7807的ProblemDetails錯誤()
    {
        this.Then回應內容應為符合Rfc7807的驗證錯誤ProblemDetails();
    }

    [Then("錯誤類型應為 \"([^\"]*)\"")]
    public void Then錯誤類型應為(string expectedType)
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.Equal(expectedType, testBase.LastProblemDetails!.Type);
    }

    // 供 Registration/ResetPassword 等多個 Feature 共用：斷言「目前操作中的驗證權杖」已被標記為已使用。
    // 呼叫端須在使用驗證權杖的 When/Given 步驟中，先以 scenarioContext.Set(token, "verificationToken") 記錄下來。
    [Then("該驗證權杖應被標記為已使用")]
    public async Task Then該驗證權杖應被標記為已使用()
    {
        var token = scenarioContext.Get<string>("verificationToken");
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var tokenHash = VerificationTokenHasher.Hash(token);
        var entity = await dbContext.VerificationTokens.SingleAsync(t => t.TokenHash == tokenHash);
        Assert.NotNull(entity.UsedAt);
    }

    [Then("欄位 \"([^\"]*)\" 的錯誤訊息應包含 \"([^\"]*)\"")]
    public void Then欄位錯誤訊息應包含(string field, string expected)
    {
        var errors = testBase.LastProblemDetails?.Errors;
        Assert.NotNull(errors);
        var messages = errors!.Single(pair => string.Equals(pair.Key, field, StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Contains(messages, message => message.Contains(expected, StringComparison.Ordinal));
    }
}
