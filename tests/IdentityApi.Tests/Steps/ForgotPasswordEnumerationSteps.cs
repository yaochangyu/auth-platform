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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class ForgotPasswordEnumerationSteps(PostgreSqlTestBase testBase)
{
    private const string Path = "/api/v1/auth/forgot-password";
    private const string Subject = "重設您的密碼";

    private readonly List<Snapshot> _memberResponses = [];
    private readonly List<Snapshot> _unknownResponses = [];
    private List<HttpStatusCode> _concurrentStatuses = [];
    private readonly List<(HttpStatusCode Status, string Body, TimeSpan Elapsed)> _batchForgotResults = [];
    private (HttpStatusCode Forgot, HttpStatusCode Second) _lockRaceStatuses;
    private string? _lockRaceEmail;

    [Given("^系統已存在一筆(已啟用|待驗證|已停權|已啟用但未設密碼|密碼登入停用)的會員，Email 為 \"([^\"]*)\"$")]
    public async Task Given會員(string state, string email)
    {
        var status = state switch
        {
            "待驗證" => MemberStatus.Pending,
            "已停權" => MemberStatus.Suspended,
            _ => MemberStatus.Active,
        };
        var seeded = await MemberSeeder.SeedMemberAsync(testBase.Factory, email, status);

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Id == seeded.Id);
        if (state == "已啟用但未設密碼")
        {
            member.PasswordHash = null;
        }

        await db.SaveChangesAsync();
        if (state == "密碼登入停用")
        {
            await LoginThrottleData.SetAsync(testBase.Factory, email, IdentityApi.Domain.LoginBackoffPolicy.DisableThreshold, disabled: true);
        }
    }

    [Given("^沒有任何會員使用 \"([^\"]*)\"$")]
    public async Task Given沒有會員(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.Members.AnyAsync(m => m.Email == email));
    }

    [When("^分別以 \"([^\"]*)\" 與未註冊的 \"([^\"]*)\" 各連續申請忘記密碼 2 次$")]
    public async Task When各申請兩次(string memberEmail, string unknownEmail)
    {
        for (var i = 0; i < 2; i++)
        {
            this._memberResponses.Add(await this.SnapshotAsync(memberEmail));
            this._unknownResponses.Add(await this.SnapshotAsync(unknownEmail));
        }
    }

    [Then("^兩者每一次回應的狀態碼、內容與標頭應完全相同（不含 traceId 與 Date）$")]
    public void Then回應相同()
    {
        foreach (var (member, unknown) in this._memberResponses.Zip(this._unknownResponses))
        {
            Assert.Equal(member.Status, unknown.Status);
            Assert.Equal(member.Body, unknown.Body);
            Assert.Equal(member.Headers, unknown.Headers);
        }
    }

    [Then("^第 1 次回應狀態碼應為 200，第 2 次應為 429 且 Retry-After 為 60$")]
    public void Then兩次狀態()
    {
        Assert.Equal(HttpStatusCode.OK, this._memberResponses[0].Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, this._memberResponses[1].Status);
        Assert.Contains("Retry-After: 60", this._memberResponses[1].Headers);
        // 限流的 429 帶 detail；這裡要的是 Email 冷卻的 429。
        Assert.DoesNotContain("\"detail\"", this._memberResponses[1].Body);
    }

    [Then("^系統不應寄給 \"([^\"]*)\" 任何信件$")]
    public async Task Then沒有信件(string email) => Assert.Equal(0, await this.CountMailAsync(email, subject: null));

    [Then("^系統寄給 \"([^\"]*)\" 的重設密碼信應為 (\\d+) 封$")]
    public async Task Then重設信數(string email, int count) => Assert.Equal(count, await this.CountMailAsync(email, Subject));

    [When("^同時以 Email \"([^\"]*)\" 送出 (\\d+) 筆忘記密碼申請$")]
    public async Task When併發申請(string email, int count)
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, count)
            .Select(_ => testBase.Client.PostAsJsonAsync(Path, new { email })));
        this._concurrentStatuses = [.. responses.Select(response => response.StatusCode)];
    }

    [Then("^應恰有 1 筆回應 200，其餘 (\\d+) 筆回應 429$")]
    public void Then併發結果(int rejected)
    {
        Assert.Equal(1, this._concurrentStatuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(rejected, this._concurrentStatuses.Count(status => status == HttpStatusCode.TooManyRequests));
    }

    [When("^使用者以 Email \"([^\"]*)\" 向另一個服務實例呼叫忘記密碼 API$")]
    public async Task When另一實例(string email)
    {
        var other = new PostgreSqlTestBase();
        await other.StartAsync();
        try
        {
            testBase.LastResponse = await other.Client.PostAsJsonAsync(Path, new { email });
        }
        finally
        {
            await other.StopAsync();
        }
    }

    [Then("^該次回應耗時應至少 (\\d+) 毫秒$")]
    public void Then耗時(int milliseconds) =>
        Assert.True(testBase.LastElapsed >= TimeSpan.FromMilliseconds(milliseconds), $"實際耗時 {testBase.LastElapsed}");

    [When("^使用者以 \"([^\"]*)\" 收到的第 (\\d+) 封註冊驗證信權杖、密碼 \"([^\"]*)\"、暱稱 \"([^\"]*)\" 呼叫完成註冊 API$")]
    public async Task When以寄出註冊信完成註冊(string email, int index, string password, string displayName)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var bodies = await db.OutboxMessages
            .Where(m => m.ToEmail.ToLower() == email.ToLower() && m.Subject == "請驗證您的會員信箱")
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Body)
            .ToListAsync();
        Assert.True(bodies.Count >= index, $"預期至少 {index} 封註冊驗證信，實際 {bodies.Count} 封");
        var match = Regex.Match(bodies[index - 1], @"token=([^\s&""]+)");
        Assert.True(match.Success, $"信件內文未含 token：{bodies[index - 1]}");

        testBase.LastResponse = await testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", new
        {
            verificationToken = Uri.UnescapeDataString(match.Groups[1].Value),
            password,
            confirmPassword = password,
            displayName,
        });
    }

    [Then("^會員 \"([^\"]*)\" 的既有 PasswordReset 權杖應已作廢$")]
    public async Task Then既有重設權杖作廢(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(m => m.Email.ToLower() == email.ToLower());
        Assert.False(await db.VerificationTokens.AnyAsync(t =>
            t.MemberId == member.Id && t.Purpose == VerificationTokenPurpose.PasswordReset && t.UsedAt == null));
    }

    [Then("^資料庫中最新註冊驗證權杖的 Email 應精確為 \"([^\"]*)\"$")]
    public async Task Then最新註冊權杖Email精確(string expectedEmail)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var token = await db.RegistrationTokens
            .Where(t => t.Email.ToLower() == expectedEmail.ToLower())
            .OrderByDescending(t => t.CreatedAt)
            .FirstAsync();
        Assert.Equal(expectedEmail, token.Email);
    }

    [Given("^已為 \"([^\"]*)\" 產生有效的註冊驗證權杖 \"([^\"]*)\"$")]
    public async Task Given產生有效註冊權杖(string email, string rawToken)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        db.RegistrationTokens.Add(new RegistrationToken
        {
            Id = Guid.NewGuid(),
            Email = email,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            ExpiresAt = now.AddHours(24),
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
    }

    [When("^鎖住 \"([^\"]*)\" 會員列後依序送出忘記密碼與申請註冊並放鎖$")]
    public Task When鎖住會員列併發忘記與註冊(string email) =>
        this.RunLockedRaceAsync(
            email,
            "SELECT 1 FROM members WHERE lower(email) = lower(@email) FOR UPDATE",
            () => testBase.Client.PostAsJsonAsync("/api/v1/auth/register", new { email }));

    [When("^鎖住 \"([^\"]*)\" 註冊權杖列後依序送出忘記密碼與完成註冊（權杖 \"([^\"]*)\"）並放鎖$")]
    public Task When鎖住註冊權杖併發忘記與完成註冊(string email, string rawToken) =>
        this.RunLockedRaceAsync(
            email,
            "SELECT 1 FROM registration_tokens WHERE lower(email) = lower(@email) AND used_at IS NULL FOR UPDATE",
            () => testBase.Client.PostAsJsonAsync("/api/v1/auth/register/complete", new
            {
                verificationToken = rawToken,
                password = "N3wPending@2026!",
                confirmPassword = "N3wPending@2026!",
                displayName = "併發完成",
            }));

    [Then("^兩筆併發請求應皆回應 200 且註冊驗證信共 1 封$")]
    public async Task Then併發忘記與註冊皆200()
    {
        Assert.Equal(HttpStatusCode.OK, this._lockRaceStatuses.Forgot);
        Assert.Equal(HttpStatusCode.OK, this._lockRaceStatuses.Second);
        Assert.Equal(1, await this.CountMailAsync(this._lockRaceEmail!, "請驗證您的會員信箱"));
    }

    [Then("^忘記密碼應回應 200 且完成註冊應回應 410$")]
    public void Then併發忘記200且完成410()
    {
        Assert.Equal(HttpStatusCode.OK, this._lockRaceStatuses.Forgot);
        Assert.Equal(HttpStatusCode.Gone, this._lockRaceStatuses.Second);
    }

    private async Task RunLockedRaceAsync(string email, string lockSql, Func<Task<HttpResponseMessage>> sendSecond)
    {
        this._lockRaceEmail = email;
        string connectionString;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            connectionString = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.GetConnectionString()!;
        }

        await using var lockConn = new NpgsqlConnection(connectionString);
        await lockConn.OpenAsync();
        await using var lockTx = await lockConn.BeginTransactionAsync();
        await using (var lockCmd = new NpgsqlCommand(lockSql, lockConn, lockTx))
        {
            lockCmd.Parameters.AddWithValue("email", email);
            Assert.NotNull(await lockCmd.ExecuteScalarAsync());
        }

        await using var pollConn = new NpgsqlConnection(connectionString);
        await pollConn.OpenAsync();

        var lockPid = lockConn.ProcessID;
        var forgotTask = testBase.Client.PostAsJsonAsync(Path, new { email });
        Task<HttpResponseMessage>? secondTask = null;
        try
        {
            var forgotPid = await WaitForBlockedPidAsync(pollConn, lockPid, forgotTask, "forgotTask 未進入資料庫列鎖等待");

            secondTask = sendSecond();
            await WaitForBlockedPidAsync(pollConn, forgotPid, secondTask, "secondTask 未進入資料庫列鎖等待");

            await lockTx.CommitAsync();
        }
        catch
        {
            try
            {
                await lockTx.RollbackAsync();
            }
            catch
            {
                // 放鎖失敗仍須嘗試回收背景請求，保留原始斷言例外。
            }

            await DrainResponseAsync(forgotTask);
            if (secondTask is not null)
            {
                await DrainResponseAsync(secondTask);
            }

            throw;
        }

        using var forgotRes = await forgotTask;
        using var secondRes = await secondTask;
        this._lockRaceStatuses = (forgotRes.StatusCode, secondRes.StatusCode);
    }

    internal static async Task DrainResponseAsync(Task<HttpResponseMessage> task)
    {
        try
        {
            using var res = await task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // 失敗路徑僅盡力回收背景請求與回應，保留原始斷言例外。
        }
    }

    internal static async Task<int> WaitForBlockedPidAsync(
        NpgsqlConnection pollConn,
        int blockerPid,
        Task<HttpResponseMessage> pendingTask,
        string failMessage)
    {
        // PostgreSQL 在同一交易內會快取 pg_stat_activity 快照，必須在交易外（autocommit）輪詢才會看到最新鎖狀態。
        await using var waitCmd = new NpgsqlCommand(
            """
            SELECT pid FROM pg_stat_activity
            WHERE datname = current_database()
              AND @blockerPid = ANY(pg_blocking_pids(pid))
            LIMIT 1
            """,
            pollConn);
        waitCmd.Parameters.AddWithValue("blockerPid", blockerPid);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (pendingTask.IsCompleted)
            {
                using var res = await pendingTask;
                var body = await res.Content.ReadAsStringAsync();
                Assert.Fail($"{failMessage}（請求已提前結束：{(int)res.StatusCode} {res.StatusCode} {body}）");
            }

            var blockedPid = await waitCmd.ExecuteScalarAsync();
            if (blockedPid is not null and not DBNull)
            {
                return Convert.ToInt32(blockedPid);
            }

            await Task.Delay(25);
        }

        Assert.Fail($"{failMessage}（blockerPid={blockerPid}）");
        return 0;
    }

    private async Task<Snapshot> SnapshotAsync(string email)
    {
        using var response = await testBase.Client.PostAsJsonAsync(Path, new { email });
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("traceId");
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order();
        return new Snapshot(response.StatusCode, body.ToJsonString(), string.Join("\n", headers));
    }

    private async Task<int> CountMailAsync(string email, string? subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.OutboxMessages.CountAsync(m => m.ToEmail == email && (subject == null || m.Subject == subject));
    }

    private record Snapshot(HttpStatusCode Status, string Body, string Headers);

    [When("^以不同來源 IP 對 (\\d+) 組不同 Email 各連續呼叫忘記密碼 API (\\d+) 次$")]
    public async Task WhenBatchForgotPasswordAsync(int groupCount, int repeatCount)
    {
        this._batchForgotResults.Clear();
        var runPrefix = Guid.NewGuid().ToString("N")[..8];
        var requestIndex = 0;
        for (var g = 0; g < groupCount; g++)
        {
            var email = $"r162-forgot-{runPrefix}-{g}@1111.com.tw";
            for (var r = 0; r < repeatCount; r++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, Path)
                {
                    Content = JsonContent.Create(new { email }),
                };
                req.Headers.Add("X-Forwarded-For", $"10.163.{requestIndex / 250 + 1}.{requestIndex % 250 + 1}");
                requestIndex++;
                var startedAt = Stopwatch.GetTimestamp();
                using var res = await testBase.Client.SendAsync(req);
                var elapsed = Stopwatch.GetElapsedTime(startedAt);
                var body = await res.Content.ReadAsStringAsync();
                this._batchForgotResults.Add((res.StatusCode, body, elapsed));
            }
        }
    }

    [Then("^這 (\\d+) 組忘記密碼應皆為第 1 次 200 與第 2 次冷卻 429，且全部 (\\d+) 次耗時應至少 (\\d+) 毫秒$")]
    public void ThenBatchForgotPasswordTiming(int expectedGroups, int expectedTotal, int minMs)
    {
        Assert.Equal(expectedTotal, this._batchForgotResults.Count);
        Assert.Equal(expectedGroups * 2, expectedTotal);

        for (var g = 0; g < expectedGroups; g++)
        {
            var first = this._batchForgotResults[g * 2];
            var second = this._batchForgotResults[g * 2 + 1];
            Assert.Equal(HttpStatusCode.OK, first.Status);
            Assert.Equal(HttpStatusCode.TooManyRequests, second.Status);
            using var doc = JsonDocument.Parse(second.Body);
            Assert.False(doc.RootElement.TryGetProperty("detail", out _), $"第 {g + 1} 組 429 不應含 detail：{second.Body}");
        }

        Assert.All(this._batchForgotResults, r =>
            Assert.True(
                r.Elapsed >= TimeSpan.FromMilliseconds(minMs),
                $"忘記密碼回應（{(int)r.Status}）耗時 {r.Elapsed.TotalMilliseconds:F2}ms < {minMs}ms"));
    }
}
