using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public partial class RegisterVerificationFirstSteps(PostgreSqlTestBase testBase)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string? _lastBodyText;
    private JsonDocument? _lastJson;
    private string? _lastEmail;
    private readonly Dictionary<string, List<string>> _tokensByEmail = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastUsedCompleteToken;

    [GeneratedRegex(@"token=([^\s&""]+)")]
    private static partial Regex TokenQueryRegex();

    [Given("使用者僅以 Email \"([^\"]*)\" 呼叫申請註冊 API")]
    [When("使用者僅以 Email \"([^\"]*)\" 呼叫申請註冊 API")]
    public async Task CallRegisterEmailOnlyAsync(string email)
    {
        this._lastEmail = email;
        var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register", new { email });
        testBase.LastResponse = response;
        this._lastBodyText = await response.Content.ReadAsStringAsync();

        this._lastJson?.Dispose();
        this._lastJson = null;

        if (!string.IsNullOrWhiteSpace(this._lastBodyText))
        {
            if (response.IsSuccessStatusCode)
            {
                this._lastJson = JsonDocument.Parse(this._lastBodyText);
            }
            else
            {
                testBase.LastProblemDetails = JsonSerializer.Deserialize<ProblemDetailsPayload>(this._lastBodyText, JsonOptions);
            }
        }

        await this.CaptureTokensForEmailAsync(email);
    }

    [When("使用者以第 (\\d+) 封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithNthTokenAsync(int oneBasedIndex, string password, string displayName)
    {
        var token = this.GetCapturedToken(this._lastEmail!, oneBasedIndex - 1);
        return this.PostCompleteAsync(token, password, displayName, null);
    }

    [When("使用者以最新一封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithLatestTokenAsync(string password, string displayName)
    {
        var tokens = this.GetCapturedTokens(this._lastEmail!);
        return this.PostCompleteAsync(tokens[^1], password, displayName, null);
    }

    [When("使用者以最新一封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 與選填手機 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithLatestTokenAndPhoneAsync(string password, string displayName, string phoneNumber)
    {
        var tokens = this.GetCapturedTokens(this._lastEmail!);
        return this.PostCompleteAsync(tokens[^1], password, displayName, phoneNumber);
    }

    [When("使用者以權杖 \"([^\"]*)\"、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithExplicitTokenAsync(string token, string password, string displayName)
        => this.PostCompleteAsync(token, password, displayName, null);

    [When("使用者以同一權杖再次呼叫完成註冊 API（密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\"）")]
    public Task CompleteWithLastTokenAgainAsync(string password, string displayName)
    {
        Assert.False(string.IsNullOrWhiteSpace(this._lastUsedCompleteToken), "尚未執行過完成註冊請求");
        return this.PostCompleteAsync(this._lastUsedCompleteToken!, password, displayName, null);
    }

    [Given("會員 \"([^\"]*)\" 已驗證綁定手機號碼 \"([^\"]*)\"")]
    public async Task GivenMemberVerifiedPhoneAsync(string email, string phoneNumber)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == email);
        member.PhoneNumber = phoneNumber;
        member.PhoneVerifiedAt = testBase.TimeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync();
    }

    [Then("申請註冊回應應僅含固定訊息且不包含 memberId、email 與 status")]
    public void AssertRegisterFixedResponse()
    {
        Assert.NotNull(this._lastJson);
        var root = this._lastJson!.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.True(root.TryGetProperty("message", out var message) && !string.IsNullOrWhiteSpace(message.GetString()));
        Assert.False(root.TryGetProperty("memberId", out _), "回應不應包含 memberId");
        Assert.False(root.TryGetProperty("email", out _), "回應不應包含 email");
        Assert.False(root.TryGetProperty("status", out _), "回應不應包含 status");
    }

    [Then("申請註冊回應應與未註冊信箱完全一致且不包含 memberId")]
    public async Task AssertSameResponseAsUnregisteredAsync()
    {
        this.AssertRegisterFixedResponse();
        var actualMessage = this._lastJson!.RootElement.GetProperty("message").GetString();

        var baselineResponse = await testBase.Client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = $"baseline-{Guid.NewGuid():N}@1111.com.tw" });
        Assert.Equal(HttpStatusCode.OK, baselineResponse.StatusCode);
        using var baselineJson = JsonDocument.Parse(await baselineResponse.Content.ReadAsStringAsync());
        Assert.Equal(baselineJson.RootElement.GetProperty("message").GetString(), actualMessage);
    }

    [Then("完成註冊回應的會員狀態應為 \"([^\"]*)\"")]
    public void AssertCompleteStatus(string expectedStatus)
    {
        Assert.NotNull(this._lastJson);
        Assert.True(this._lastJson!.RootElement.TryGetProperty("status", out var statusProp));
        Assert.Equal(expectedStatus, statusProp.GetString());
    }

    [Then("資料庫中不應存在 Email 為 \"([^\"]*)\" 的會員")]
    public async Task AssertMemberDoesNotExistAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var exists = await dbContext.Members.AnyAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.False(exists, $"不應在驗證前建立會員 {email}");
    }

    [Then("資料庫中應有 (\\d+) 封寄給 \"([^\"]*)\" 的註冊驗證信")]
    public async Task AssertRegistrationEmailCountAsync(int expectedCount, string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var count = await dbContext.OutboxMessages
            .CountAsync(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == "請驗證您的會員信箱");
        Assert.Equal(expectedCount, count);
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員狀態應為 \"([^\"]*)\"")]
    public async Task AssertMemberStatusAsync(string email, string expectedStatus)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(expectedStatus, member.Status.ToString());
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員狀態應為 \"([^\"]*)\" 且手機號碼為 \"([^\"]*)\"")]
    public async Task AssertMemberStatusAndPhoneAsync(string email, string expectedStatus, string expectedPhone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Equal(expectedPhone, member.PhoneNumber);
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員狀態應為 \"([^\"]*)\" 且手機號碼為空")]
    public async Task AssertMemberStatusAndEmptyPhoneAsync(string email, string expectedStatus)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Null(member.PhoneNumber);
    }

    [Then("錯誤標題應包含 \"([^\"]*)\"")]
    public void AssertProblemTitleContains(string expectedSubstring)
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.Contains(expectedSubstring, testBase.LastProblemDetails!.Title ?? string.Empty);
    }

    [Then("錯誤標題不應包含 \"([^\"]*)\"")]
    public void AssertProblemTitleNotContains(string unexpectedSubstring)
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.DoesNotContain(unexpectedSubstring, testBase.LastProblemDetails!.Title ?? string.Empty);
    }

    private async Task PostCompleteAsync(string token, string password, string displayName, string? phoneNumber)
    {
        this._lastUsedCompleteToken = token;
        var payload = new
        {
            verificationToken = token,
            password,
            confirmPassword = password,
            displayName,
            phoneNumber,
        };

        var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", payload);
        testBase.LastResponse = response;
        this._lastBodyText = await response.Content.ReadAsStringAsync();

        this._lastJson?.Dispose();
        this._lastJson = null;

        if (!string.IsNullOrWhiteSpace(this._lastBodyText))
        {
            if (response.IsSuccessStatusCode)
            {
                this._lastJson = JsonDocument.Parse(this._lastBodyText);
            }
            else
            {
                testBase.LastProblemDetails = JsonSerializer.Deserialize<ProblemDetailsPayload>(this._lastBodyText, JsonOptions);
            }
        }
    }

    private async Task CaptureTokensForEmailAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var bodies = await dbContext.OutboxMessages
            .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == "請驗證您的會員信箱")
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Body)
            .ToListAsync();

        var tokens = new List<string>();
        foreach (var body in bodies)
        {
            var match = TokenQueryRegex().Match(body);
            if (match.Success)
            {
                tokens.Add(match.Groups[1].Value);
            }
        }

        this._tokensByEmail[email] = tokens;
    }

    private List<string> GetCapturedTokens(string email)
    {
        Assert.True(
            this._tokensByEmail.TryGetValue(email, out var tokens) && tokens.Count > 0,
            $"尚未在寄給 {email} 的 Outbox 驗證信中找到 token");
        return tokens!;
    }

    private string GetCapturedToken(string email, int index)
    {
        var tokens = this.GetCapturedTokens(email);
        Assert.True(index >= 0 && index < tokens.Count, $"預期至少 {index + 1} 封驗證信，實際只有 {tokens.Count} 封");
        return tokens[index];
    }
}
