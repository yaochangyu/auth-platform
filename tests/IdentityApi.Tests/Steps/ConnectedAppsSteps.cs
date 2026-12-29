using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class ConnectedAppsSteps(PostgreSqlTestBase testBase, ScenarioContext scenarioContext)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private HttpResponseMessage _response = null!;
    private ConnectedAppListResponse? _listResponse;
    private IdentityApiWebApplicationFactory? _countingFactory;
    private HttpClient? _countingClient;
    private QueryCountingInterceptor? _queryCounter;
    private Guid _countingMemberId;
    private string? _countingCookie;
    private int _baselineQueryCount;
    private int _secondQueryCount;

    [Given("該會員已授權應用程式「([^」]*)」")]
    public async Task Given該會員已授權應用程式(string appName)
    {
        var email = scenarioContext.Get<string>("email");
        var memberId = await this.GetMemberIdAsync(email);
        var grant = await ConnectedAppSeeder.SeedGrantAsync(testBase.Factory, memberId, appName);

        scenarioContext.Set(grant.Id, "grantId");
        scenarioContext.Set(grant.Id, $"grant:{appName}");
    }

    [Given("另一位會員已授權應用程式「([^」]*)」")]
    public async Task Given另一位會員已授權應用程式(string appName)
    {
        var otherEmail = $"connected-apps-other-{Guid.NewGuid():N}@1111.com.tw";
        var otherMember = await MemberSeeder.SeedMemberAsync(testBase.Factory, otherEmail, MemberStatus.Active);
        var grant = await ConnectedAppSeeder.SeedGrantAsync(testBase.Factory, otherMember.Id, appName);

        scenarioContext.Set(grant.Id, $"grant:{appName}");
    }

    [When("使用者攜帶該 Session Cookie 呼叫取得已連結應用程式清單 API")]
    public async Task When使用者攜帶該SessionCookie呼叫取得已連結應用程式清單Api()
    {
        var cookie = scenarioContext.Get<string>("sessionCookie");
        await this.GetListAsync(cookie);
    }

    [When("使用者未攜帶 Session Cookie 呼叫取得已連結應用程式清單 API")]
    public async Task When使用者未攜帶SessionCookie呼叫取得已連結應用程式清單Api()
    {
        await this.GetListAsync(null);
    }

    [Then("回應內容應包含一筆應用程式「([^」]*)」的授權紀錄")]
    public void Then回應內容應包含一筆應用程式的授權紀錄(string appName)
    {
        Assert.NotNull(this._listResponse);
        Assert.Contains(this._listResponse!.Items, item => item.AppName == appName);
    }

    [Then("回應內容的 totalCount 應為 (\\d+)")]
    public void Then回應內容的TotalCount應為(int expected)
    {
        Assert.NotNull(this._listResponse);
        Assert.Equal(expected, this._listResponse!.TotalCount);
    }

    [When("使用者攜帶該 Session Cookie 撤銷該應用程式的授權")]
    public async Task When使用者攜帶該SessionCookie撤銷該應用程式的授權()
    {
        var cookie = scenarioContext.Get<string>("sessionCookie");
        var grantId = scenarioContext.Get<Guid>("grantId");
        await this.DeleteAsync(cookie, grantId);
    }

    [When("使用者攜帶該 Session Cookie 撤銷「([^」]*)」的授權")]
    public async Task When使用者攜帶該SessionCookie撤銷指定應用程式的授權(string appName)
    {
        var cookie = scenarioContext.Get<string>("sessionCookie");
        var grantId = scenarioContext.Get<Guid>($"grant:{appName}");
        await this.DeleteAsync(cookie, grantId);
    }

    [When("使用者未攜帶 Session Cookie 撤銷編號為隨機 UUID 的應用程式授權")]
    public async Task When使用者未攜帶SessionCookie撤銷編號為隨機Uuid的應用程式授權()
    {
        await this.DeleteAsync(null, Guid.NewGuid());
    }

    [When("使用者攜帶該 Session Cookie 撤銷編號為不存在的應用程式授權")]
    public async Task When使用者攜帶該SessionCookie撤銷編號為不存在的應用程式授權()
    {
        var cookie = scenarioContext.Get<string>("sessionCookie");
        await this.DeleteAsync(cookie, Guid.NewGuid());
    }

    [Then("再次查詢已連結應用程式清單應不再包含「([^」]*)」")]
    public async Task Then再次查詢已連結應用程式清單應不再包含(string appName)
    {
        var cookie = scenarioContext.Get<string>("sessionCookie");
        await this.GetListAsync(cookie);
        Assert.DoesNotContain(this._listResponse!.Items, item => item.AppName == appName);
    }

    [Then("該筆授權紀錄應被標記為已撤銷")]
    public async Task Then該筆授權紀錄應被標記為已撤銷()
    {
        var grantId = scenarioContext.Get<Guid>("grantId");
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var id = grantId.ToString();
        var status = await dbContext.Database.SqlQuery<string>($"select status as \"Value\" from openiddict_authorizations where id = {id}").SingleAsync();
        Assert.Equal("revoked", status);
    }

    [Then("^該授權底下的 Token 應全部失效$")]
    public async Task Then授權底下的Token失效()
    {
        var id = scenarioContext.Get<Guid>("grantId").ToString();
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var valid = await dbContext.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from openiddict_tokens where authorization_id = {id} and status = 'valid'").SingleAsync();
        Assert.Equal(0, valid);
    }

    [Then("^應用程式「([^」]*)」授權底下的 Token 應仍然有效$")]
    public async Task Then授權底下的Token仍有效(string appName)
    {
        var id = scenarioContext.Get<Guid>($"grant:{appName}").ToString();
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var valid = await dbContext.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from openiddict_tokens where authorization_id = {id} and status = 'valid'").SingleAsync();
        Assert.Equal(1, valid);
    }

    [Given("^該會員另有第一方自動建立的 ad-hoc 授權「([^」]*)」與已撤銷的授權「([^」]*)」$")]
    public async Task Given其他類型授權(string adHocApp, string revokedApp)
    {
        var memberId = await this.GetMemberIdAsync(scenarioContext.Get<string>("email"));
        await ConnectedAppSeeder.SeedGrantAsync(testBase.Factory, memberId, adHocApp, type: "ad-hoc");
        await ConnectedAppSeeder.SeedGrantAsync(testBase.Factory, memberId, revokedApp, status: "revoked");
    }

    [Then("^回應內容不應包含應用程式「([^」]*)」$")]
    public void Then回應不含應用程式(string appName)
    {
        Assert.DoesNotContain(this._listResponse!.Items, item => item.AppName == appName);
    }

    [Then("^回應內容的應用程式「([^」]*)」授權範疇應為 \"([^\"]*)\"$")]
    public void Then回應範疇(string appName, string scopes)
    {
        Assert.Equal(scopes.Split(',', StringSplitOptions.TrimEntries), this._listResponse!.Items.Single(item => item.AppName == appName).Scopes);
    }

    private async Task GetListAsync(string? cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/connected-apps");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        this._response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = this._response;

        if (this._response.StatusCode == HttpStatusCode.OK)
        {
            this._listResponse = await this._response.Content.ReadFromJsonAsync<ConnectedAppListResponse>(JsonOptions);
        }
        else
        {
            testBase.LastProblemDetails = await this._response.Content.ReadFromJsonAsync<ProblemDetailsPayload>(JsonOptions);
        }
    }

    private async Task DeleteAsync(string? cookie, Guid grantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/connected-apps/{grantId}");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        this._response = await testBase.Client.SendAsync(request);
        testBase.LastResponse = this._response;

        if (this._response.StatusCode != HttpStatusCode.NoContent)
        {
            testBase.LastProblemDetails = await this._response.Content.ReadFromJsonAsync<ProblemDetailsPayload>(JsonOptions);
        }
    }

    private async Task<Guid> GetMemberIdAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await dbContext.Members.SingleAsync(m => m.Email == email);
        return member.Id;
    }

    [Given("該會員授權了欄位同意狀態各異的應用程式")]
    public async Task Given欄位同意狀態各異的應用程式()
    {
        var memberId = await this.GetMemberIdAsync(scenarioContext.Get<string>("email"));
        var approvedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var (before, after) = (approvedAt.AddMinutes(-1), approvedAt.AddMinutes(1));

        await this.SeedFieldAppAsync(memberId, "欄位混合",
            approved: [("nickname", true), ("email", false), ("birthday", true), ("education", true)],
            consents:
            [
                ("nickname", approvedAt, null), // 與欄位加入時間相同：有效
                ("email", after, null), // 同意時是必填、現已改選填
                ("birthday", before, null), // 早於欄位重新加入：失效
                ("education", after, after), // 已撤回
                ("job_title", after, null), // 目前未核准
            ],
            approvedAt);
        await this.SeedFieldAppAsync(memberId, "尚未同意任何欄位", [("nickname", true)], [], approvedAt);
        await this.SeedFieldAppAsync(memberId, "沒有核准欄位", [], [("nickname", after, null)], approvedAt);
    }

    [Then("應用程式「([^」]*)」的同意欄位應為 \"([^\"]*)\"")]
    public void Then同意欄位應為(string appName, string expected)
    {
        var item = this._listResponse!.Items.Single(x => x.AppName == appName);
        Assert.Equal(expected, string.Join(',', item.ConsentedFields.Select(x => $"{x.Field}:{(x.Required ? "必填" : "選填")}")));
    }

    private async Task SeedFieldAppAsync(
        Guid memberId,
        string appName,
        (string Field, bool Required)[] approved,
        (string Field, DateTimeOffset ConsentedAt, DateTimeOffset? RevokedAt)[] consents,
        DateTimeOffset approvedAt)
    {
        var grant = await ConnectedAppSeeder.SeedGrantAsync(testBase.Factory, memberId, appName);
        var grantId = grant.Id.ToString();
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var clientId = await db.Database.SqlQuery<string>($"select a.client_id as \"Value\" from openiddict_applications a join openiddict_authorizations z on z.application_id = a.id where z.id = {grantId}").SingleAsync();
        var devAppId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"insert into developer_applications (id, owner_member_id, client_id, name, description, contact_email, purpose, status, created_at, updated_at) values ({devAppId}, {memberId}, {clientId}, {appName}, '測試應用', 'dev@example.com', '測試用途', 1, {approvedAt}, {approvedAt})");
        foreach (var (field, required) in approved)
        {
            await db.Database.ExecuteSqlAsync($"insert into developer_application_field_consents (id, application_id, stage, field, required, purpose, added_at) values ({Guid.NewGuid()}, {devAppId}, 'approved', {field}, {required}, '測試用途', {approvedAt})");
        }

        foreach (var (field, consentedAt, revokedAt) in consents)
        {
            await db.Database.ExecuteSqlAsync($"insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at, revoked_at) values ({Guid.NewGuid()}, {grantId}, {memberId}, {clientId}, {field}, true, '測試用途', {consentedAt}, {revokedAt})");
        }
    }

    private static readonly string[] SeedFields = ["nickname", "email", "birthday", "education", "job_title"];

    [Given("初始化可計算查詢次數的測試伺服器，且會員已登入並授權 (\\d+) 個應用程式")]
    public async Task Given可計算查詢次數測試伺服器(int count)
    {
        this._queryCounter = new QueryCountingInterceptor();
        this._countingFactory = new IdentityApiWebApplicationFactory(TestRunHooks.ConnectionString)
        {
            DisableEmailDispatchWorker = true,
        };
        this._countingFactory.DbInterceptors.Add(this._queryCounter);
        this._countingFactory.AuthDbInterceptors.Add(this._queryCounter);
        this._countingClient = this._countingFactory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            BaseAddress = new Uri("https://auth.1111.com.tw"),
        });

        var email = $"connected-nplus1-{Guid.NewGuid():N}@1111.com.tw";
        var member = await MemberSeeder.SeedMemberAsync(this._countingFactory, email, MemberStatus.Active, "P@ssw0rd2026!");
        this._countingMemberId = member.Id;
        using var loginRes = await this._countingClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "P@ssw0rd2026!", null));
        loginRes.EnsureSuccessStatusCode();
        this._countingCookie = loginRes.Headers.GetValues("Set-Cookie").First();

        var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
        for (var i = 1; i <= count; i++)
        {
            await SeedTimedGrantAsync(this._countingFactory, member.Id, $"應用-{i}", baseTime.AddMinutes(i), SeedFields[(i - 1) % SeedFields.Length]);
        }
    }

    [When("查詢已連結應用程式清單並記錄查詢次數為基準")]
    public async Task When查詢並記錄基準查詢次數()
    {
        this._queryCounter!.Reset();
        using (this._queryCounter.BeginScope())
        {
            await this.GetCountingListAsync();
        }
        this._baselineQueryCount = this._queryCounter.Count;
        Assert.True(this._baselineQueryCount > 0, "應有實際執行資料庫查詢");
    }

    [When("該會員再授權 (\\d+) 個應用程式後再次查詢已連結應用程式清單")]
    public async Task When再授權並再次查詢(int extraCount)
    {
        var baseTime = DateTimeOffset.UtcNow;
        for (var i = 1; i <= extraCount; i++)
        {
            var index = 2 + i;
            await SeedTimedGrantAsync(this._countingFactory!, this._countingMemberId, $"應用-{index}", baseTime.AddMinutes(i), SeedFields[(index - 1) % SeedFields.Length]);
        }

        this._queryCounter!.Reset();
        using (this._queryCounter.BeginScope())
        {
            await this.GetCountingListAsync();
        }
        this._secondQueryCount = this._queryCounter.Count;
    }

    [Then("第二次查詢的資料庫查詢次數不應高於基準")]
    public void Then查詢次數不應高於基準()
    {
        Assert.True(
            this._secondQueryCount <= this._baselineQueryCount,
            $"查詢次數隨應用數量增加（2 個時 {this._baselineQueryCount} 次，5 個時 {this._secondQueryCount} 次）");
    }

    [Then("清單應包含全部 (\\d+) 個應用程式並依授權時間由新到舊排序")]
    public void Then清單包含全部並依授權時間排序(int expectedCount)
    {
        Assert.NotNull(this._listResponse);
        Assert.Equal(expectedCount, this._listResponse!.TotalCount);
        Assert.Equal(expectedCount, this._listResponse.Items.Count);
        Assert.Equal(
            ["應用-5", "應用-4", "應用-3", "應用-2", "應用-1"],
            this._listResponse.Items.Select(x => x.AppName).ToArray());
        Assert.Equal(
            ["job_title", "education", "birthday", "email", "nickname"],
            this._listResponse.Items.Select(x => Assert.Single(x.ConsentedFields).Field).ToArray());
        Assert.All(this._listResponse.Items, item =>
        {
            Assert.NotNull(item.LastUsedAt);
            Assert.Equal(5, (item.LastUsedAt.Value - item.AuthorizedAt).TotalSeconds, precision: 3);
            Assert.Contains("openid", item.Scopes);
        });
    }

    [AfterScenario]
    public void DisposeCountingFactory()
    {
        this._countingClient?.Dispose();
        this._countingFactory?.Dispose();
    }

    private async Task GetCountingListAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/connected-apps");
        request.Headers.Add("Cookie", this._countingCookie);
        this._response = await this._countingClient!.SendAsync(request);
        this._response.EnsureSuccessStatusCode();
        this._listResponse = await this._response.Content.ReadFromJsonAsync<ConnectedAppListResponse>(JsonOptions);
    }

    private static async Task SeedTimedGrantAsync(
        IdentityApiWebApplicationFactory factory, Guid memberId, string appName, DateTimeOffset authorizedAt, string field)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var applicationId = Guid.NewGuid().ToString();
        var clientId = "app_" + Guid.NewGuid().ToString("N");
        var grantId = Guid.NewGuid();
        var tokenId = Guid.NewGuid().ToString();
        var consentId = Guid.NewGuid();
        var devAppId = Guid.NewGuid();
        var devConsentId = Guid.NewGuid();
        var subject = memberId.ToString();
        await db.Database.ExecuteSqlAsync($"insert into openiddict_applications (id, client_id, display_name) values ({applicationId}, {clientId}, {appName})");
        await db.Database.ExecuteSqlAsync($"insert into openiddict_authorizations (id, application_id, creation_date, scopes, status, subject, type) values ({grantId.ToString()}, {applicationId}, {authorizedAt}, '[\"openid\",\"profile\"]', 'valid', {subject}, 'permanent')");
        await db.Database.ExecuteSqlAsync($"insert into openiddict_tokens (id, authorization_id, creation_date, status, subject) values ({tokenId}, {grantId.ToString()}, {authorizedAt.AddSeconds(5)}, 'valid', {subject})");
        // 同一授權兩筆不同時間的 Token（較舊的後寫入）：最後使用時間須取最新那筆
        await db.Database.ExecuteSqlAsync($"insert into openiddict_tokens (id, authorization_id, creation_date, status, subject) values ({Guid.NewGuid().ToString()}, {grantId.ToString()}, {authorizedAt.AddSeconds(2)}, 'valid', {subject})");
        await db.Database.ExecuteSqlAsync($"insert into developer_applications (id, owner_member_id, client_id, name, description, contact_email, purpose, status, created_at, updated_at) values ({devAppId}, {memberId}, {clientId}, {appName}, '測試應用', 'dev@example.com', '測試用途', 1, {authorizedAt}, {authorizedAt})");
        await db.Database.ExecuteSqlAsync($"insert into developer_application_field_consents (id, application_id, stage, field, required, purpose, added_at) values ({devConsentId}, {devAppId}, 'approved', {field}, true, '測試用途', {authorizedAt.AddMinutes(-1)})");
        await db.Database.ExecuteSqlAsync($"insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at) values ({consentId}, {grantId.ToString()}, {memberId}, {clientId}, {field}, true, '測試用途', {authorizedAt})");
    }

    private sealed class QueryCountingInterceptor : DbCommandInterceptor
    {
        // TestServer 不流動 ExecutionContext（AsyncLocal 傳不到伺服器端）；本情境獨占一台伺服器且停用背景工作，用實例旗標即可
        private volatile bool _active;
        private int _count;

        public int Count => Volatile.Read(ref this._count);

        public void Reset() => Interlocked.Exchange(ref this._count, 0);

        public IDisposable BeginScope()
        {
            this._active = true;
            return new ScopeGuard(this);
        }

        private void TryCount()
        {
            if (this._active)
            {
                Interlocked.Increment(ref this._count);
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            this.TryCount();
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.TryCount();
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            this.TryCount();
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            this.TryCount();
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        private sealed class ScopeGuard(QueryCountingInterceptor owner) : IDisposable
        {
            public void Dispose() => owner._active = false;
        }
    }
}
