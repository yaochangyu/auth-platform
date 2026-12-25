using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// ponytail: 整個 Test Run 共用同一個容器化資料庫、情境間不重置，
// 因此各情境需使用不重複的 Email/Token 避免互相污染；資料量大時可改用 Respawn 做情境級重置。
[Binding]
public partial class RegistrationSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private HttpResponseMessage _response = null!;
    private CompleteRegistrationResponse? _completeResponse;
    private VerifyEmailResponse? _verifyEmailResponse;
    private string? _seededEmail;
    private string? _originalPasswordHash;
    private string? _lastRegistrationToken;

    [GeneratedRegex(@"token=([^\s&""]+)")]
    private static partial Regex TokenQueryRegex();

    [When("使用者以下列資料完成兩步驟註冊")]
    public async Task When使用者以下列資料完成兩步驟註冊(DataTable table)
    {
        var row = table.Rows[0];
        await this.RegisterAndCompleteAsync(row["email"], row["password"], row["confirmPassword"], row["displayName"], null);
    }

    [When("使用者以下列資料進行註冊驗證測試")]
    public async Task When使用者以下列資料進行註冊驗證測試(DataTable table)
    {
        var row = table.Rows[0];
        var email = row["email"];
        if (email == "not-an-email")
        {
            this._response = await this.PostRegisterOnlyAsync(email);
            testBase.LastResponse = this._response;
            testBase.LastProblemDetails = await this._response.Content.ReadFromJsonAsync<ProblemDetailsPayload>(JsonOptions);
            return;
        }

        var uniqueEmail = $"val-{Guid.NewGuid():N}@1111.com.tw";
        var token = await this.RequestRegistrationTokenAsync(uniqueEmail);
        this._response = await this.PostCompleteAsync(token, row["password"], row["confirmPassword"], row["displayName"], null);
    }

    [Given("使用者填寫 Email \"([^\"]*)\" 密碼 \"([^\"]*)\" 確認密碼 \"([^\"]*)\" 暱稱 \"([^\"]*)\" 手機 \"([^\"]*)\" 完成兩步驟註冊")]
    [When("使用者填寫 Email \"([^\"]*)\" 密碼 \"([^\"]*)\" 確認密碼 \"([^\"]*)\" 暱稱 \"([^\"]*)\" 手機 \"([^\"]*)\" 完成兩步驟註冊")]
    public async Task When使用者填寫Email密碼確認密碼暱稱手機完成兩步驟註冊(string email, string password, string confirmPassword, string displayName, string phoneNumber)
    {
        scenarioContext.Set(email, "email");
        await this.RegisterAndCompleteAsync(email, password, confirmPassword, displayName, phoneNumber);
    }

    [Then("資料庫中該會員的手機號碼應為 \"([^\"]*)\"")]
    public async Task Then資料庫中該會員的手機號碼應為(string phoneNumber)
    {
        var email = scenarioContext.Get<string>("email");
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == email);
        Assert.Equal(phoneNumber, member.PhoneNumber);
    }

    [Then("資料庫中該會員的手機號碼應為空")]
    public async Task Then手機號碼應為空()
    {
        var email = scenarioContext.Get<string>("email");
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Null((await dbContext.Members.SingleAsync(m => m.Email == email)).PhoneNumber);
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員手機號碼仍為 \"([^\"]*)\"")]
    public async Task Then某會員手機號碼仍為(string email, string phoneNumber)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(phoneNumber, (await dbContext.Members.SingleAsync(m => m.Email == email)).PhoneNumber);
    }

    [Then("資料庫中應有 (\\d+) 封寄給 \"([^\"]*)\" 的驗證信")]
    public async Task Then驗證信封數(int count, string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(count, await dbContext.OutboxMessages.CountAsync(m => m.ToEmail == email && m.Subject == "請驗證您的會員信箱"));
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員暱稱仍為 \"([^\"]*)\"")]
    public async Task Then某會員暱稱仍為(string email, string displayName)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(displayName, (await dbContext.Members.SingleAsync(m => m.Email == email)).DisplayName);
    }

    [Given("系統已存在一筆 Email 為 \"([^\"]*)\" 且狀態為 Pending 的會員")]
    public async Task Given系統已存在一筆EmailStatusPending的會員(string email)
    {
        var member = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Pending);
        this._seededEmail = email;
        this._originalPasswordHash = member.PasswordHash;
    }

    [When("使用者以相同 Email 再次呼叫申請註冊 API")]
    public async Task When使用者以相同Email再次呼叫申請註冊Api()
    {
        this._response = await this.PostRegisterOnlyAsync(this._seededEmail!);
        testBase.LastResponse = this._response;
    }

    [Given("系統已存在一筆尚未驗證信箱的 LDAP 員工及其有效的員工驗證權杖 \"([^\"]*)\"")]
    public async Task Given系統已存在一筆尚未驗證信箱的Ldap員工及其有效的員工驗證權杖(string token)
    {
        await this.SeedEmployeeWithTokenAsync("verify-emp-success@1111.com.tw", token, expired: false, emailVerified: false);
    }

    [Given("系統已存在一筆已過期或已使用的員工驗證權杖 \"([^\"]*)\"")]
    public async Task Given系統已存在一筆已過期或已使用的員工驗證權杖(string token)
    {
        await this.SeedEmployeeWithTokenAsync("verify-emp-expired@1111.com.tw", token, expired: true, emailVerified: false);
    }

    [Given("系統已存在一筆已完成信箱驗證的 LDAP 員工及其尚未使用的員工驗證權杖 \"([^\"]*)\"")]
    public async Task Given系統已存在一筆已完成信箱驗證的Ldap員工及其尚未使用的員工驗證權杖(string token)
    {
        await this.SeedEmployeeWithTokenAsync("verify-emp-active@1111.com.tw", token, expired: false, emailVerified: true);
    }

    [When("使用者攜帶驗證權杖 \"([^\"]*)\" 呼叫 Email 驗證 API")]
    public async Task When使用者攜帶驗證權杖呼叫Email驗證Api(string token)
    {
        scenarioContext.Set(token, "verificationToken");
        await this.PostVerifyEmailAsync(token);
    }

    [When("使用者攜帶空白驗證權杖呼叫 Email 驗證 API")]
    public async Task When使用者攜帶空白驗證權杖呼叫Email驗證Api()
    {
        await this.PostVerifyEmailAsync(string.Empty);
    }

    [Then("回應內容的會員狀態應為 \"([^\"]*)\"")]
    public void Then回應內容的會員狀態應為(string status)
    {
        var actual = this._completeResponse?.Status ?? this._verifyEmailResponse?.Status;
        Assert.NotNull(actual);
        Assert.Equal(status, actual.ToString());
    }

    [Then("系統應將該註冊驗證權杖標記為已使用")]
    public async Task Then系統應將該註冊驗證權杖標記為已使用()
    {
        Assert.NotNull(this._lastRegistrationToken);
        var tokenHash = VerificationTokenHasher.Hash(this._lastRegistrationToken);
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var token = await dbContext.RegistrationTokens.SingleAsync(t => t.TokenHash == tokenHash);
        Assert.NotNull(token.UsedAt);
    }

    [Then("系統應為該 Email \"([^\"]*)\" 寫入一筆驗證信 Outbox 訊息")]
    public async Task Then系統應為該Email寫入一筆驗證信Outbox訊息(string email)
    {
        await this.AssertOutboxMessageExistsAsync(email);
    }

    [Then("系統應為該會員派發一筆新的驗證信 Outbox 訊息")]
    public async Task Then系統應為該會員派發一筆新的驗證信Outbox訊息()
    {
        await this.AssertOutboxMessageExistsAsync(this._seededEmail!);
    }

    [Then("錯誤內容應包含 \"([^\"]*)\" 欄位的錯誤訊息")]
    public void Then錯誤內容應包含欄位的錯誤訊息(string field)
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.True(testBase.LastProblemDetails?.Errors?.ContainsKey(field) ?? false);
    }

    [Then("該會員的密碼雜湊應維持原始值未被覆蓋")]
    public async Task Then該會員的密碼雜湊應維持原始值未被覆蓋()
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == this._seededEmail);
        Assert.Equal(this._originalPasswordHash, member.PasswordHash);
    }

    private async Task RegisterAndCompleteAsync(string email, string password, string confirmPassword, string displayName, string? phoneNumber)
    {
        var token = await this.RequestRegistrationTokenAsync(email);
        this._lastRegistrationToken = token;
        this._response = await this.PostCompleteAsync(token, password, confirmPassword, displayName, phoneNumber);
    }

    private async Task<string> RequestRegistrationTokenAsync(string email)
    {
        var registerRes = await this.PostRegisterOnlyAsync(email);
        Assert.Equal(HttpStatusCode.OK, registerRes.StatusCode);

        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var msg = await dbContext.OutboxMessages
            .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == "請驗證您的會員信箱")
            .OrderByDescending(m => m.CreatedAt)
            .FirstAsync();
        var match = TokenQueryRegex().Match(msg.Body);
        Assert.True(match.Success, "驗證信內應包含權杖");
        return match.Groups[1].Value;
    }

    private async Task<HttpResponseMessage> PostRegisterOnlyAsync(string email)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
        {
            Content = JsonContent.Create(new RegisterRequest(email)),
        };
        req.Headers.Add("X-Forwarded-For", $"10.200.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");
        return await testBase.Client.SendAsync(req);
    }

    private async Task<HttpResponseMessage> PostCompleteAsync(string token, string password, string confirmPassword, string displayName, string? phoneNumber)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register/complete")
        {
            Content = JsonContent.Create(new CompleteRegistrationRequest(token, password, confirmPassword, displayName, phoneNumber)),
        };
        req.Headers.Add("X-Forwarded-For", $"10.201.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");
        var res = await testBase.Client.SendAsync(req);
        testBase.LastResponse = res;

        if (res.StatusCode == HttpStatusCode.Created)
        {
            this._completeResponse = await res.Content.ReadFromJsonAsync<CompleteRegistrationResponse>(JsonOptions);
        }
        else
        {
            testBase.LastProblemDetails = await res.Content.ReadFromJsonAsync<ProblemDetailsPayload>(JsonOptions);
        }

        return res;
    }

    private async Task PostVerifyEmailAsync(string token)
    {
        var request = new VerifyEmailRequest(token);
        this._response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/verify-email", request);
        testBase.LastResponse = this._response;

        if (this._response.StatusCode == HttpStatusCode.OK)
        {
            this._verifyEmailResponse = await this._response.Content.ReadFromJsonAsync<VerifyEmailResponse>(JsonOptions);
        }
        else
        {
            testBase.LastProblemDetails = await this._response.Content.ReadFromJsonAsync<ProblemDetailsPayload>(JsonOptions);
        }
    }

    private async Task SeedEmployeeWithTokenAsync(
        string email,
        string token,
        bool expired,
        bool emailVerified)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = DateTimeOffset.UtcNow;
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "LDAP 員工",
            AuthSource = AuthSources.Ldap,
            Role = "employee",
            LdapEntryUuid = Guid.NewGuid(),
            PasswordHash = null,
            Status = MemberStatus.Active,
            EmailVerifiedAt = emailVerified ? now : null,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
        };
        dbContext.Members.Add(member);

        dbContext.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(token),
            Purpose = VerificationTokenPurpose.EmployeeEmailVerification,
            ExpiresAt = expired ? now.AddHours(-1) : now.AddHours(1),
            CreatedAt = now,
        });

        await dbContext.SaveChangesAsync();
    }

    private async Task AssertOutboxMessageExistsAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var exists = await dbContext.OutboxMessages.AnyAsync(message => message.ToEmail == email);
        Assert.True(exists);
    }
}
