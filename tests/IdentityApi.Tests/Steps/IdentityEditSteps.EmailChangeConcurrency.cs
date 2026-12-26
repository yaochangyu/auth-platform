using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #174、#182：並行申請 Email 變更。
public partial class IdentityEditSteps
{
    private int[] _parallelStatuses = [];
    private int _reapplyStatus;
    private int _confirmOldTokenStatus;
    private int _delayedRequestStatus;
    private string _delayedRequestBody = string.Empty;
    private int _concurrentOpStatus;
    private readonly SlowVerificationTokenWrites _slowTokenWrites = new();
    private readonly MemberRowLockGate _memberLockGate = new();

    [Given("^放慢變更權杖寫入的測試伺服器$")]
    public Task Given放慢權杖寫入() => testBase.StartAsync(factory =>
    {
        factory.DbInterceptors.Add(this._slowTokenWrites);
        factory.DbInterceptors.Add(this._memberLockGate);
    });

    [When("^會員 \"([^\"]*)\" 同時申請將 Email 變更為 \"([^\"]*)\" 與 \"([^\"]*)\"$")]
    public async Task When同時申請(string email, string first, string second) =>
        this._parallelStatuses = await Task.WhenAll(new[] { first, second }.Select(newEmail => Task.Run(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
            {
                Content = JsonContent.Create(new { newEmail = this.A(newEmail), currentPassword = "P@ssw0rd2026!" }),
            };
            request.Headers.Add("Cookie", this._cookieByEmail[email]);
            using var response = await testBase.Client.SendAsync(request);
            return (int)response.StatusCode;
        })));

    [When("^會員 \"([^\"]*)\" 申請變更為 \"([^\"]*)\" 並同時確認寄到 \"([^\"]*)\" 的舊權杖$")]
    public async Task When重新申請並同時確認舊權杖(string email, string newEmail, string oldRecipient)
    {
        var token = this._tokenByRecipient[this.A(oldRecipient)];
        var writingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this._slowTokenWrites.OnTokenWriting = writingStarted;
        try
        {
            var reapplyTask = Task.Run(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
                {
                    Content = JsonContent.Create(new { newEmail = this.A(newEmail), currentPassword = "P@ssw0rd2026!" }),
                };
                request.Headers.Add("Cookie", this._cookieByEmail[email]);
                using var response = await testBase.Client.SendAsync(request);
                return (int)response.StatusCode;
            });

            await writingStarted.Task;
            var confirmTask = Task.Run(async () =>
            {
                using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/confirm-email-change", new { verificationToken = token });
                return (int)response.StatusCode;
            });

            this._reapplyStatus = await reapplyTask;
            this._confirmOldTokenStatus = await confirmTask;
        }
        finally
        {
            this._slowTokenWrites.OnTokenWriting = null;
        }
    }

    [Then("^重新申請應回應 (\\d+) 且確認舊權杖應回應 (\\d+)$")]
    public void Then重新申請與確認舊權杖狀態碼(int expectedReapply, int expectedConfirm)
    {
        Assert.Equal(expectedReapply, this._reapplyStatus);
        Assert.Equal(expectedConfirm, this._confirmOldTokenStatus);
    }

    [Then("^會員 \"([^\"]*)\" 應只有 (\\d+) 個有效的 Email 變更權杖$")]
    public async Task Then有效權杖數(string email, int expected)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        var actual = await db.VerificationTokens.CountAsync(token => token.Member!.Email == this.A(email)
            && token.Purpose == VerificationTokenPurpose.EmailChange && token.UsedAt == null && token.ExpiresAt >= now);
        var statusSummary = this._parallelStatuses.Length > 0
            ? string.Join(",", this._parallelStatuses)
            : $"delayed={this._delayedRequestStatus}, op={this._concurrentOpStatus}";
        Assert.True(expected == actual, $"有效權杖應為 {expected} 個，實際 {actual} 個；回應 {statusSummary}");
    }

    [Then("^兩次申請的回應狀態碼應為 (\\d+) 與 (\\d+)$")]
    public void Then兩次狀態碼(int first, int second) => Assert.Equal([first, second], this._parallelStatuses.Order().ToArray());

    // 延後寫入新權杖，讓兩個請求都在任一方寫入前查完，競態每次都重現；支援可控 gate 供 #182 驗證列鎖等待。
    private sealed class SlowVerificationTokenWrites : SaveChangesInterceptor
    {
        public TaskCompletionSource? OnTokenWriting { get; set; }
        private TaskCompletionSource<int>? _blockerPidReady;
        private TaskCompletionSource? _allowWriteCommit;

        public (Task<int> BlockerPidTask, Action Release) ArmHold()
        {
            var pidReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var allow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            this._blockerPidReady = pidReady;
            this._allowWriteCommit = allow;
            return (pidReady.Task, () =>
            {
                this._blockerPidReady = null;
                this._allowWriteCommit = null;
                allow.TrySetResult();
            });
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<VerificationToken>().Any(entry => entry.State == EntityState.Added))
            {
                this.OnTokenWriting?.TrySetResult();
                if (this._blockerPidReady is { } pidReady && this._allowWriteCommit is { } allow)
                {
                    var npgsqlConn = (NpgsqlConnection)eventData.Context.Database.GetDbConnection();
                    pidReady.TrySetResult(npgsqlConn.ProcessID);
                    await allow.Task.WaitAsync(cancellationToken);
                }
                else
                {
                    await Task.Delay(500, cancellationToken);
                }
            }

            return result;
        }
    }

    // #182：讓申請在通過密碼／2FA 檢查後、進入會員列鎖前暫停，確保另一請求先取得會員列鎖並提交。
    [When("^會員 \"([^\"]*)\" 申請將 Email 變更為 \"([^\"]*)\" 並於取得會員鎖前由\"([^\"]*)\"先提交$")]
    public Task When申請於取得會員鎖前由另一操作先提交(string email, string newEmail, string operation) =>
        this.RunDelayedRequestRaceAsync(email, this._cookieByEmail[email], newEmail, operation);

    [When("^會員 \"([^\"]*)\" 於另一台裝置申請將 Email 變更為 \"([^\"]*)\" 並於取得會員鎖前由原裝置\"([^\"]*)\"先提交$")]
    public Task When跨裝置申請於取得會員鎖前由原裝置先提交(string email, string newEmail, string operation) =>
        this.RunDelayedRequestRaceAsync(email, this._otherCookieByEmail[email], newEmail, operation);

    private async Task RunDelayedRequestRaceAsync(string email, string requestCookie, string newEmail, string operation)
    {
        var (waiting, release) = this._memberLockGate.Arm();
        var requestTask = this.SendRequestEmailChangeAsync(requestCookie, newEmail);
        try
        {
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));
            using var opResponse = await this.SendRaceOperationAsync(email, operation);
            Assert.Equal(HttpStatusCode.OK, opResponse.StatusCode);
        }
        catch
        {
            release();
            try
            {
                await requestTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 僅盡力回收背景請求，保留原始斷言例外。
            }

            throw;
        }

        release();
        (this._delayedRequestStatus, this._delayedRequestBody) = await requestTask;
    }

    [When("^會員 \"([^\"]*)\" 申請將 Email 變更為 \"([^\"]*)\" 並於寫入權杖前同時\"([^\"]*)\"$")]
    public async Task When申請於寫入權杖前同時操作(string email, string newEmail, string operation)
    {
        string connectionString;
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            connectionString = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.GetConnectionString()!;
        }

        await using var pollConn = new NpgsqlConnection(connectionString);
        await pollConn.OpenAsync();

        var (blockerPidTask, release) = this._slowTokenWrites.ArmHold();
        var requestTask = this.SendRequestEmailChangeAsync(this._cookieByEmail[email], newEmail);
        Task<HttpResponseMessage>? opTask = null;
        try
        {
            var blockerPid = await blockerPidTask.WaitAsync(TimeSpan.FromSeconds(10));
            opTask = this.SendRaceOperationAsync(email, operation);
            await ForgotPasswordEnumerationSteps.WaitForBlockedPidAsync(
                pollConn, blockerPid, opTask, $"並行「{operation}」未進入資料庫列鎖等待");
        }
        catch
        {
            release();
            if (opTask is not null)
            {
                await ForgotPasswordEnumerationSteps.DrainResponseAsync(opTask);
            }

            try
            {
                await requestTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 僅盡力回收背景請求，保留原始斷言例外。
            }

            throw;
        }

        release();
        (this._delayedRequestStatus, this._delayedRequestBody) = await requestTask;
        using var opResponse = await opTask;
        this._concurrentOpStatus = (int)opResponse.StatusCode;
    }

    [Then("^延後提交的 Email 變更申請應回應 (\\d+)$")]
    public void Then延後申請回應(int expected) => Assert.Equal(expected, this._delayedRequestStatus);

    [Then("^延後申請的錯誤類型應為 \"([^\"]*)\"$")]
    public void Then延後申請錯誤類型(string expectedType)
    {
        using var doc = JsonDocument.Parse(this._delayedRequestBody);
        Assert.Equal(expectedType, doc.RootElement.GetProperty("type").GetString());
    }

    [Then("^申請與並行操作應分別回應 (\\d+) 與 (\\d+)$")]
    public void Then申請與並行操作回應(int expectedRequest, int expectedOp)
    {
        Assert.Equal(expectedRequest, this._delayedRequestStatus);
        Assert.Equal(expectedOp, this._concurrentOpStatus);
    }

    private async Task<HttpResponseMessage> SendRaceOperationAsync(string email, string operation)
    {
        var cookie = this._cookieByEmail[email];
        return operation switch
        {
            "改密碼" => await this.SendWithCookieAsync(
                HttpMethod.Put,
                "/api/v1/member/password",
                new { currentPassword = "P@ssw0rd2026!", newPassword = "New-P@ssw0rd2026!", confirmPassword = "New-P@ssw0rd2026!" },
                cookie),
            "重設密碼" => await testBase.Client.PostAsJsonAsync(
                "/api/v1/auth/reset-password",
                new { verificationToken = this._resetToken, newPassword = "New-P@ssw0rd2026!", confirmPassword = "New-P@ssw0rd2026!" }),
            "啟用 Authenticator" => await this.SendPostWithCookieAsync(
                $"{TwoFactorBase}/totp/enable",
                new { code = this.CodeNow(email) },
                cookie),
            "綁定 Email 驗證碼" => await this.SendPostWithCookieAsync(
                $"{TwoFactorBase}/email-otp/enable",
                new { code = await this.RecentEmailCodeAsync(email) },
                cookie),
            "登出所有裝置" => await this.SendPostWithCookieAsync(
                "/api/v1/member/sessions/logout-all",
                new { currentPassword = "P@ssw0rd2026!" },
                cookie),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };
    }

    private async Task<(int StatusCode, string Body)> SendRequestEmailChangeAsync(string cookie, string newEmail)
    {
        using var response = await this.SendPostWithCookieAsync(
            "/api/v1/member/email-change",
            new { newEmail = this.A(newEmail), currentPassword = "P@ssw0rd2026!" },
            cookie);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> SendWithCookieAsync(HttpMethod method, string path, object payload, string cookie)
    {
        using var req = new HttpRequestMessage(method, path) { Content = JsonContent.Create(payload) };
        req.Headers.Add("Cookie", cookie);
        return await testBase.Client.SendAsync(req);
    }

    private sealed class MemberRowLockGate : DbCommandInterceptor
    {
        private int _armed;
        private TaskCompletionSource? _onWaiting;
        private TaskCompletionSource? _allowProceed;

        public (Task Waiting, Action Release) Arm()
        {
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            this._onWaiting = waiting;
            this._allowProceed = allow;
            Interlocked.Exchange(ref this._armed, 1);
            return (waiting.Task, () =>
            {
                Interlocked.Exchange(ref this._armed, 0);
                allow.TrySetResult();
            });
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            this.GateAsync(command, result, cancellationToken);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            this.GateAsync(command, result, cancellationToken);

        private async ValueTask<InterceptionResult<T>> GateAsync<T>(DbCommand command, InterceptionResult<T> result, CancellationToken cancellationToken)
        {
            if (command.CommandText.Contains("from members", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("for no key update", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref this._armed, 0) == 1)
            {
                this._onWaiting?.TrySetResult();
                if (this._allowProceed is { } allow)
                {
                    await allow.Task.WaitAsync(cancellationToken);
                }
            }

            return result;
        }
    }
}
