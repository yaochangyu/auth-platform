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
    private readonly List<(HttpStatusCode Status, TimeSpan Elapsed)> _batchRegisterResults = [];
    private readonly List<HttpStatusCode> _concurrentCompleteStatuses = [];

    private string? _lastBodyText;
    private JsonDocument? _lastJson;
    private string? _lastEmail;
    private string? _lastUsedCompleteToken;
    private Guid? _recordedMemberId;
    private string? _recordedSecurityStamp;
    private string? _recordedDisplayName;
    private readonly List<HttpStatusCode> _indexRaceStatuses = [];
    private string? _indexRaceEmail;

    [GeneratedRegex(@"token=([^\s&""]+)")]
    private static partial Regex TokenQueryRegex();

    private sealed record Snapshot(HttpStatusCode Status, string Body, string Headers, TimeSpan Elapsed);

    [Given("系統已存在一筆 LDAP 員工會員，Email 為 \"([^\"]*)\"")]
    public Task GivenLdapEmployeeAsync(string email)
        => this.SeedLdapEmployeeAsync(email, MemberStatus.Active);

    [Given("系統已存在一筆狀態為 Pending 的 LDAP 員工會員，Email 為 \"([^\"]*)\"")]
    public Task GivenPendingLdapEmployeeAsync(string email)
        => this.SeedLdapEmployeeAsync(email, MemberStatus.Pending);

    private async Task SeedLdapEmployeeAsync(string email, MemberStatus status)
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
            Status = status,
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

    [Given("會員 \"([^\"]*)\" 尚有未使用的 PasswordReset 權杖且已達密碼登入停用")]
    public async Task GivenPendingMemberHasResetTokenAndDisabledLoginAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        var now = testBase.TimeProvider.GetUtcNow();
        dbContext.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(VerificationTokenGenerator.Generate()),
            Purpose = VerificationTokenPurpose.PasswordReset,
            ExpiresAt = now.AddMinutes(30),
            CreatedAt = now,
        });
        await dbContext.SaveChangesAsync();
        await LoginThrottleData.SetAsync(testBase.Factory, email, IdentityApi.Domain.LoginBackoffPolicy.DisableThreshold, disabled: true);
    }

    [Given("記錄會員 \"([^\"]*)\" 的原始 Id 與 SecurityStamp")]
    public async Task GivenRecordOriginalMemberIdAndStampAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        this._recordedMemberId = member.Id;
        this._recordedSecurityStamp = member.SecurityStamp;
    }

    [Given("記錄會員 \"([^\"]*)\" 的原始 Id 與既有暱稱")]
    public async Task GivenRecordOriginalMemberIdAndDisplayNameAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        this._recordedMemberId = member.Id;
        this._recordedDisplayName = member.DisplayName;
    }

    [Given("會員 \"([^\"]*)\" 持有一筆舊的 EmailVerification 權杖 \"([^\"]*)\"")]
    public async Task GivenMemberHasLegacyEmailVerificationTokenAsync(string email, string rawToken)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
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

    [When("使用者以含前後空白的 Email \"([^\"]*)\" 呼叫申請註冊 API")]
    public Task CallRegisterPaddedEmailAsync(string email)
        => this.SendRegisterPayloadAsync(email, new { email = $" {email} " });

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
        const string expectedMessage = "請到信箱收信，依信中說明完成下一步。";
        var all = this._targetSnapshots.Concat(this._unknownSnapshots).ToList();
        var first = all[0];
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var message = JsonDocument.Parse(first.Body).RootElement.GetProperty("message").GetString();
        Assert.Equal(expectedMessage, message);

        foreach (var snap in all)
        {
            Assert.Equal(first.Status, snap.Status);
            Assert.Equal(first.Body, snap.Body);
            Assert.Equal(first.Headers, snap.Headers);
            Assert.True(snap.Elapsed >= TimeSpan.FromMilliseconds(minMilliseconds), $"回應耗時 {snap.Elapsed}");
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

    [Then("資料庫中不應存在 Email 為 \"([^\"]*)\" 的註冊驗證權杖")]
    public async Task AssertRegistrationTokenDoesNotExistAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var exists = await dbContext.RegistrationTokens.AnyAsync(t => t.Email.ToLower() == email.ToLower());
        Assert.False(exists, $"不應為 {email} 核發註冊驗證權杖");
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的 LDAP 員工會員狀態應為 \"([^\"]*)\" 且無本機密碼")]
    public async Task AssertLdapMemberStatusAndNoPasswordAsync(string email, string expectedStatus)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(AuthSources.Ldap, member.AuthSource);
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Null(member.PasswordHash);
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

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員應保留原始 Id、狀態為 \"([^\"]*)\"、暱稱為 \"([^\"]*)\"、手機號碼為空、已更新 SecurityStamp、寫入 EmailVerifiedAt 與 PasswordChangedAt、舊權杖全數作廢、無密碼歷史且退避與停用已清除")]
    public async Task AssertPendingMemberUpdatedInPlaceFullAsync(string email, string expectedStatus, string expectedDisplayName)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == email);
        Assert.Equal(this._recordedMemberId, member.Id);
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Equal(expectedDisplayName, member.DisplayName);
        Assert.Null(member.PhoneNumber);
        Assert.Null(member.PhoneVerifiedAt);
        Assert.NotEqual(this._recordedSecurityStamp, member.SecurityStamp);
        Assert.NotNull(member.EmailVerifiedAt);
        Assert.NotNull(member.PasswordChangedAt);
        Assert.False(await dbContext.VerificationTokens.AnyAsync(t => t.MemberId == member.Id && t.UsedAt == null));
        Assert.Equal(0, await dbContext.PasswordHistories.CountAsync(h => h.MemberId == member.Id));
        Assert.False(await dbContext.LoginBackoffs.AnyAsync(b => b.AccountKey == $"m:{member.Id}"));
        Assert.False(await dbContext.LoginThrottles.AnyAsync(t => t.AccountKey == $"m:{member.Id}" && (t.DisabledAt != null || t.FailedCount > 0)));
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員狀態為 \"([^\"]*)\"、手機號碼為 \"([^\"]*)\" 且 PhoneVerifiedAt 為空")]
    public async Task AssertMemberStatusPhoneAndUnverifiedAsync(string email, string expectedStatus, string expectedPhone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(expectedStatus, member.Status.ToString());
        Assert.Equal(expectedPhone, member.PhoneNumber);
        Assert.Null(member.PhoneVerifiedAt);
    }

    [Then("資料庫中 Email 為 \"([^\"]*)\" 的會員應保留原始 Id 與既有暱稱")]
    public async Task AssertMemberPreservedIdAndDisplayNameAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.Equal(this._recordedMemberId, member.Id);
        Assert.Equal(this._recordedDisplayName, member.DisplayName);
    }

    [When("兩筆僅 Email 大小寫不同的註冊權杖 \"([^\"]*)\" 與 \"([^\"]*)\" 同時呼叫完成註冊")]
    public async Task ConcurrentCompleteDifferentCaseAsync(string emailA, string emailB)
    {
        this._indexRaceEmail = emailA;
        var tokenA = VerificationTokenGenerator.Generate();
        var tokenB = VerificationTokenGenerator.Generate();
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var now = testBase.TimeProvider.GetUtcNow();
            dbContext.RegistrationTokens.AddRange(
                new RegistrationToken { Id = Guid.NewGuid(), Email = emailA, TokenHash = VerificationTokenHasher.Hash(tokenA), ExpiresAt = now.AddHours(24), CreatedAt = now },
                new RegistrationToken { Id = Guid.NewGuid(), Email = emailB, TokenHash = VerificationTokenHasher.Hash(tokenB), ExpiresAt = now.AddHours(24), CreatedAt = now });
            await dbContext.SaveChangesAsync();
        }

        this._indexRaceStatuses.Clear();
        var tasks = new[] { tokenA, tokenB }.Select(async (t, idx) =>
        {
            using var res = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", new
            {
                verificationToken = t,
                password = "P@ssw0rd2026!",
                confirmPassword = "P@ssw0rd2026!",
                displayName = $"索引競態{idx}",
            });
            return res.StatusCode;
        });
        this._indexRaceStatuses.AddRange(await Task.WhenAll(tasks));
    }

    [Then("該 (\\d+) 筆完成註冊應恰有 1 筆回應 201、1 筆回應 409 且資料庫只有 1 筆會員")]
    public async Task AssertIndexRaceAsync(int total)
    {
        Assert.Equal(total, this._indexRaceStatuses.Count);
        Assert.Equal(1, this._indexRaceStatuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(1, this._indexRaceStatuses.Count(s => s == HttpStatusCode.Conflict));
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.Equal(1, await dbContext.Members.CountAsync(m => m.Email.ToLower() == this._indexRaceEmail!.ToLower()));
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

    [When("以不同來源 IP 對 (\\d+) 組不同 Email 各連續呼叫申請註冊 API (\\d+) 次")]
    public async Task BatchRegisterAsync(int groupCount, int repeatCount)
    {
        this._batchRegisterResults.Clear();
        var runPrefix = Guid.NewGuid().ToString("N")[..8];
        var requestIndex = 0;
        for (var g = 0; g < groupCount; g++)
        {
            var email = $"r162-reg-{runPrefix}-{g}@1111.com.tw";
            for (var r = 0; r < repeatCount; r++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
                {
                    Content = JsonContent.Create(new { email }),
                };
                req.Headers.Add("X-Forwarded-For", $"10.162.{requestIndex / 250 + 1}.{requestIndex % 250 + 1}");
                requestIndex++;
                var startedAt = Stopwatch.GetTimestamp();
                using var res = await testBase.Client.SendAsync(req);
                this._batchRegisterResults.Add((res.StatusCode, Stopwatch.GetElapsedTime(startedAt)));
            }
        }
    }

    [Then("這 (\\d+) 次申請註冊回應狀態碼應皆為 (\\d+)，且每一次耗時應至少 (\\d+) 毫秒")]
    public void AssertBatchRegisterTiming(int expectedCount, int expectedStatus, int minMs)
    {
        Assert.Equal(expectedCount, this._batchRegisterResults.Count);
        Assert.All(this._batchRegisterResults, r =>
        {
            Assert.Equal((HttpStatusCode)expectedStatus, r.Status);
            Assert.True(
                r.Elapsed >= TimeSpan.FromMilliseconds(minMs),
                $"申請註冊回應耗時 {r.Elapsed.TotalMilliseconds:F2}ms < {minMs}ms");
        });
    }
}
