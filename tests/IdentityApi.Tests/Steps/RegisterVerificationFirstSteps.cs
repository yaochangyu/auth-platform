using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public partial class RegisterVerificationFirstSteps(PostgreSqlTestBase testBase)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string RegisterSubject = "請驗證您的會員信箱";
    private const string ExistingAccountSubject = "您已有帳號";

    private readonly string _scenarioIp = $"10.117.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";
    private readonly Dictionary<string, List<string>> _tokensByEmail = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Snapshot> _targetSnapshots = [];
    private readonly List<Snapshot> _unknownSnapshots = [];
    private readonly List<(HttpStatusCode Status, TimeSpan Elapsed)> _concurrentRegisterResults = [];
    private readonly List<HttpStatusCode> _concurrentCompleteStatuses = [];

    private string? _lastBodyText;
    private JsonDocument? _lastJson;
    private string? _lastEmail;
    private string? _lastUsedCompleteToken;
    private Guid? _recordedMemberId;

    [GeneratedRegex(@"token=([^\s&""]+)")]
    private static partial Regex TokenQueryRegex();

    private sealed record Snapshot(HttpStatusCode Status, string Body, string Headers, TimeSpan Elapsed);

    [Given("系統已存在一筆 LDAP 員工會員，Email 為 \"([^\"]*)\"")]
    public async Task GivenLdapEmployeeAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        dbContext.Members.Add(new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "LDAP 員工",
            AuthSource = AuthSources.Ldap,
            Role = "employee",
            LdapEntryUuid = Guid.NewGuid(),
            PasswordHash = null,
            Status = MemberStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = testBase.TimeProvider.GetUtcNow(),
        });
        await dbContext.SaveChangesAsync();
    }

    [Given("系統已存在一筆狀態為 Pending 的會員，Email 為 \"([^\"]*)\"，密碼為 \"([^\"]*)\"，暱稱 \"([^\"]*)\"，手機 \"([^\"]*)\"")]
    public async Task GivenPendingMemberWithProfileAsync(string email, string password, string displayName, string phone)
    {
        var seeded = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, MemberStatus.Pending, password);
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Id == seeded.Id);
        member.DisplayName = displayName;
        member.PhoneNumber = phone;
        await dbContext.SaveChangesAsync();
    }

    [Given("記錄會員 \"([^\"]*)\" 的原始 Id")]
    public async Task GivenRecordOriginalMemberIdAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        this._recordedMemberId = (await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower())).Id;
    }

    [Given("該會員持有一筆舊的 EmailVerification 權杖 \"([^\"]*)\"")]
    public async Task GivenMemberHasLegacyEmailVerificationTokenAsync(string rawToken)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.OrderByDescending(m => m.CreatedAt).FirstAsync();
        var now = testBase.TimeProvider.GetUtcNow();
        dbContext.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.EmailVerification,
            ExpiresAt = now.AddHours(24),
            CreatedAt = now,
        });
        await dbContext.SaveChangesAsync();
    }

    [Given("使用者僅以 Email \"([^\"]*)\" 呼叫申請註冊 API")]
    [When("使用者僅以 Email \"([^\"]*)\" 呼叫申請註冊 API")]
    public Task CallRegisterEmailOnlyAsync(string email)
        => this.SendRegisterPayloadAsync(email, new { email });

    [When("使用者以 Email \"([^\"]*)\" 並多帶密碼 \"([^\"]*)\" 與暱稱 \"([^\"]*)\" 呼叫申請註冊 API")]
    public Task CallRegisterWithExtraFieldsAsync(string email, string password, string displayName)
        => this.SendRegisterPayloadAsync(email, new { email, password, confirmPassword = password, displayName });

    [When("分別以 \"([^\"]*)\" 與未註冊的 \"([^\"]*)\" 各連續申請註冊 (\\d+) 次")]
    public async Task CompareSnapshotsAsync(string targetEmail, string unknownEmail, int count)
    {
        this._targetSnapshots.Clear();
        this._unknownSnapshots.Clear();
        for (var i = 0; i < count; i++)
        {
            this._targetSnapshots.Add(await this.SnapshotRegisterAsync(targetEmail, $"{this._scenarioIp}"));
            this._unknownSnapshots.Add(await this.SnapshotRegisterAsync(unknownEmail, $"10.118.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}"));
        }
    }

    [Then("兩者每一次申請註冊的回應狀態碼、整份內容與標頭（排除 Date）應完全相同，且各自耗時至少 (\\d+) 毫秒")]
    public void AssertSnapshotsEqual(int minMilliseconds)
    {
        foreach (var (target, unknown) in this._targetSnapshots.Zip(this._unknownSnapshots))
        {
            Assert.Equal(unknown.Status, target.Status);
            Assert.Equal(unknown.Body, target.Body);
            Assert.Equal(unknown.Headers, target.Headers);
            Assert.True(target.Elapsed >= TimeSpan.FromMilliseconds(minMilliseconds), $"目標耗時 {target.Elapsed}");
            Assert.True(unknown.Elapsed >= TimeSpan.FromMilliseconds(minMilliseconds), $"基準耗時 {unknown.Elapsed}");
        }
    }

    [When("使用者以第 (\\d+) 封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithNthTokenAsync(int oneBasedIndex, string password, string displayName)
    {
        var token = this.GetCapturedToken(this._lastEmail!, oneBasedIndex - 1);
        return this.PostCompleteAsync(token, password, password, displayName, null);
    }

    [When("使用者以最新一封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithLatestTokenAsync(string password, string displayName)
    {
        var tokens = this.GetCapturedTokens(this._lastEmail!);
        return this.PostCompleteAsync(tokens[^1], password, password, displayName, null);
    }

    [When("使用者以最新一封註冊驗證信的權杖、密碼 \"([^\"]*)\"、確認密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithLatestTokenAndConfirmAsync(string password, string confirmPassword, string displayName)
    {
        var tokens = this.GetCapturedTokens(this._lastEmail!);
        return this.PostCompleteAsync(tokens[^1], password, confirmPassword, displayName, null);
    }

    [When("使用者以最新一封註冊驗證信的權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 與選填手機 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithLatestTokenAndPhoneAsync(string password, string displayName, string phoneNumber)
    {
        var tokens = this.GetCapturedTokens(this._lastEmail!);
        return this.PostCompleteAsync(tokens[^1], password, password, displayName, phoneNumber);
    }

    [When("使用者以權杖 \"([^\"]*)\"、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API")]
    public Task CompleteWithExplicitTokenAsync(string token, string password, string displayName)
        => this.PostCompleteAsync(token, password, password, displayName, null);

    [When("使用者以同一權杖再次呼叫完成註冊 API（密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\"）")]
    public Task CompleteWithLastTokenAgainAsync(string password, string displayName)
    {
        Assert.False(string.IsNullOrWhiteSpace(this._lastUsedCompleteToken), "尚未執行過完成註冊請求");
        return this.PostCompleteAsync(this._lastUsedCompleteToken!, password, password, displayName, null);
    }

    [When("同時以 \"([^\"]*)\" 與 \"([^\"]*)\" 混合大小寫並行申請註冊 (\\d+) 筆")]
    public async Task ConcurrentRegisterAsync(string emailA, string emailB, int count)
    {
        this._lastEmail = emailA;
        this._concurrentRegisterResults.Clear();
        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            var email = i % 2 == 0 ? emailA : emailB;
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
            {
                Content = JsonContent.Create(new { email }),
            };
            req.Headers.Add("X-Forwarded-For", this._scenarioIp);
            var startedAt = Stopwatch.GetTimestamp();
            using var res = await testBase.Client.SendAsync(req);
            var elapsed = Stopwatch.GetElapsedTime(startedAt);
            return (res.StatusCode, elapsed);
        });
        this._concurrentRegisterResults.AddRange(await Task.WhenAll(tasks));
        await this.CaptureTokensForEmailAsync(emailA);
    }

    [Then("該 (\\d+) 筆並行申請註冊應全部回應 200 且只寄出 1 封註冊驗證信")]
    public async Task AssertConcurrentRegisterAsync(int expectedCount)
    {
        Assert.Equal(expectedCount, this._concurrentRegisterResults.Count);
        Assert.All(this._concurrentRegisterResults, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        await this.AssertEmailCountBySubjectAsync(1, this._lastEmail!, RegisterSubject);
    }

    [When("使用最新一封註冊驗證信的權杖並行送出 (\\d+) 筆完成註冊請求")]
    public async Task ConcurrentCompleteAsync(int count)
    {
        var token = this.GetCapturedTokens(this._lastEmail!)[^1];
        this._concurrentCompleteStatuses.Clear();
        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            using var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", new
            {
                verificationToken = token,
                password = "P@ssw0rd2026!",
                confirmPassword = "P@ssw0rd2026!",
                displayName = $"並行會員{i}",
            });
            return res.StatusCode;
        });
        this._concurrentCompleteStatuses.AddRange(await Task.WhenAll(tasks));
    }

    [Then("該 (\\d+) 筆並行完成註冊應恰有 1 筆回應 201、1 筆回應 410 且資料庫只有 1 筆會員")]
    public async Task AssertConcurrentCompleteAsync(int total)
    {
        Assert.Equal(total, this._concurrentCompleteStatuses.Count);
        Assert.Equal(1, this._concurrentCompleteStatuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(1, this._concurrentCompleteStatuses.Count(s => s == HttpStatusCode.Gone));
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await dbContext.Members.CountAsync(m => m.Email.ToLower() == this._lastEmail!.ToLower()));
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
    public Task AssertRegistrationEmailCountAsync(int expectedCount, string email)
        => this.AssertEmailCountBySubjectAsync(expectedCount, email, RegisterSubject);

    [Then("資料庫中應有 (\\d+) 封寄給 \"([^\"]*)\" 的註冊驗證信，且連結指向 \"([^\"]*)\"")]
    public async Task AssertRegistrationEmailCountAndLinkAsync(int expectedCount, string email, string expectedPath)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var messages = await dbContext.OutboxMessages
            .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == RegisterSubject)
            .ToListAsync();
        Assert.Equal(expectedCount, messages.Count);
        Assert.All(messages, m => Assert.Contains(expectedPath, m.Body));
    }

    [Then("資料庫中應有 (\\d+) 封寄給 \"([^\"]*)\" 的已有帳號通知信")]
    public Task AssertExistingAccountEmailCountAsync(int expectedCount, string email)
        => this.AssertEmailCountBySubjectAsync(expectedCount, email, ExistingAccountSubject);

    [Then("\"([^\"]*)\"、\"([^\"]*)\"、\"([^\"]*)\" 收到的已有帳號通知信內容應完全相同，含登入與忘記密碼連結且不含 token 與帳號狀態")]
    public async Task AssertExistingAccountEmailsConsistentAsync(string email1, string email2, string email3)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var bodies = new List<string>();
        foreach (var email in new[] { email1, email2, email3 })
        {
            var msg = await dbContext.OutboxMessages
                .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == ExistingAccountSubject)
                .SingleAsync();
            Assert.Contains("/login", msg.Body);
            Assert.Contains("/forgot-password", msg.Body);
            Assert.DoesNotContain("token=", msg.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Active", msg.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Suspended", msg.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("停權", msg.Body);
            Assert.DoesNotContain("LDAP", msg.Body, StringComparison.OrdinalIgnoreCase);
            bodies.Add(msg.Body);
        }

        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal(bodies[0], bodies[2]);
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員狀態應為 \"([^\"]*)\"")]
    public async Task AssertMemberStatusAsync(string email, string expectedStatus)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(expectedStatus, member.Status.ToString());
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員應保留原始 Id、狀態為 \"([^\"]*)\"、暱稱為 \"([^\"]*)\" 且手機號碼為空")]
    public async Task AssertPendingMemberUpdatedInPlaceAsync(string email, string expectedStatus, string expectedDisplayName)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == email);
        Assert.Equal(this._recordedMemberId, member.Id);
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Equal(expectedDisplayName, member.DisplayName);
        Assert.Null(member.PhoneNumber);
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

    [Then("錯誤標題應為 \"([^\"]*)\"")]
    public void AssertProblemTitleExact(string expectedTitle)
    {
        Assert.NotNull(testBase.LastProblemDetails);
        Assert.Equal(expectedTitle, testBase.LastProblemDetails!.Title);
    }

    [Then("登入失敗 401 回應（排除 traceId）應與密碼錯誤基準完全一致")]
    public async Task AssertLogin401MatchesBaselineAsync()
    {
        var actualText = await testBase.LastResponse!.Content.ReadAsStringAsync();
        var actualNode = JsonNode.Parse(actualText)!.AsObject();
        actualNode.Remove("traceId");

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = $"baseline-{Guid.NewGuid():N}@1111.com.tw", password = "WrongPassword@1!" }),
        };
        req.Headers.Add("X-Forwarded-For", $"10.119.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");
        using var baselineRes = await testBase.Client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, baselineRes.StatusCode);
        var baselineNode = JsonNode.Parse(await baselineRes.Content.ReadAsStringAsync())!.AsObject();
        baselineNode.Remove("traceId");

        Assert.Equal(baselineNode.ToJsonString(), actualNode.ToJsonString());
    }

    private async Task SendRegisterPayloadAsync(string email, object payload)
    {
        this._lastEmail = email;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
        {
            Content = JsonContent.Create(payload),
        };
        req.Headers.Add("X-Forwarded-For", this._scenarioIp);
        var startedAt = Stopwatch.GetTimestamp();
        var response = await testBase.Client.SendAsync(req);
        testBase.LastElapsed = Stopwatch.GetElapsedTime(startedAt);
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

    private async Task<Snapshot> SnapshotRegisterAsync(string email, string ip)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
        {
            Content = JsonContent.Create(new { email }),
        };
        req.Headers.Add("X-Forwarded-For", ip);
        var startedAt = Stopwatch.GetTimestamp();
        using var response = await testBase.Client.SendAsync(req);
        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var bodyText = await response.Content.ReadAsStringAsync();
        var body = JsonNode.Parse(bodyText)!.AsObject();
        body.Remove("traceId");
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(h => h.Key != "Date")
            .OrderBy(h => h.Key)
            .Select(h => $"{h.Key}: {string.Join(",", h.Value)}");
        return new Snapshot(response.StatusCode, body.ToJsonString(), string.Join("\n", headers), elapsed);
    }

    private async Task PostCompleteAsync(string token, string password, string confirmPassword, string displayName, string? phoneNumber)
    {
        this._lastUsedCompleteToken = token;
        var payload = new
        {
            verificationToken = token,
            password,
            confirmPassword,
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

    private async Task AssertEmailCountBySubjectAsync(int expectedCount, string email, string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var count = await dbContext.OutboxMessages
            .CountAsync(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == subject);
        Assert.Equal(expectedCount, count);
    }

    private async Task CaptureTokensForEmailAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var bodies = await dbContext.OutboxMessages
            .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == RegisterSubject)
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
