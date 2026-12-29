extern alias admin;
extern alias developer;

using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using admin::AdminApi.Infrastructure;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class FirstAdminSetupSteps(PostgreSqlTestBase testBase)
{
    private const string StrongPassword = "P@ssw0rd2026!";
    private const int SetupTokenEventId = 1070;

    internal readonly List<(string Cookie, string Path)> _devices = [];
    internal readonly Dictionary<string, Member> _seeded = [];
    internal readonly List<int> _statuses = [];
    private readonly string _databaseName = $"setup_{Guid.NewGuid():N}";

    private string? _database;
    private string _token = string.Empty;
    private string _previousToken = string.Empty;
    internal string? _clientIp;
    private readonly SuperAdminQueryGate _gate = new();

    internal string ConnectionString => this._database!;
    internal AdministratorDataAccessSteps.CommandCounter Commands { get; } = new();
    internal List<Task<HttpResponseMessage>> Pending { get; } = [];

    [AfterScenario("first-admin-setup", "administrator-management", "member-suspension")]
    public async Task 移除情境資料庫()
    {
        if (this._database is null)
        {
            return;
        }

        await testBase.StopAsync();
        await using (var scenario = new NpgsqlConnection(this._database))
        {
            NpgsqlConnection.ClearPool(scenario);
        }

        await ExecuteAsync(TestRunHooks.ConnectionString, $"drop database {this._databaseName} with (force)");
    }

    [Given("全新資料庫上啟動的測試伺服器")]
    public async Task Given全新資料庫上啟動的測試伺服器()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.StartServerAsync();
    }

    [Given("全新資料庫上啟動的測試伺服器，並放寬限流")]
    public async Task Given放寬限流()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.StartServerAsync(factory => factory.Settings["RateLimiting:PermitLimit"] = "100");
    }

    [Given("全新資料庫上啟動的測試伺服器，可暫停超級管理員查詢")]
    public async Task Given可暫停超級管理員查詢()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.StartServerAsync(factory => factory.DbInterceptors.Add(this._gate));
    }

    // 停用寄信 Worker：讓寄信佇列的內容與指令計數只受請求影響。
    [Given("全新資料庫上啟動的測試伺服器，可計算資料庫指令")]
    public async Task Given可計算指令()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.StartServerAsync(factory =>
        {
            factory.DisableEmailDispatchWorker = true;
            factory.DbInterceptors.Add(this.Commands);
        });
    }

    [Given("全新資料庫上啟動的測試伺服器，但沒有稽核資料表")]
    public async Task Given沒有稽核資料表()
    {
        await this.CreateDatabaseAsync(withAuditLogs: false);
        await this.StartServerAsync();
    }

    [Given("全新資料庫中已有一位超級管理員")]
    public async Task Given已有一位超級管理員()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.SeedAsync("admin@1111.com.tw", StrongPassword, MemberStatus.Active, "super_admin");
    }

    [Given("在該資料庫上啟動測試伺服器")]
    public Task Given在該資料庫上啟動測試伺服器() => this.StartServerAsync();

    [Given("全新資料庫上以舊的 Auth:SeedAdminEmail 與 Auth:SeedAdminPassword 設定啟動的測試伺服器")]
    public async Task Given舊的種子管理員設定()
    {
        await this.CreateDatabaseAsync(withAuditLogs: true);
        await this.StartServerAsync(factory =>
        {
            // 舊的種子器在 RequireHttps=true 時直接略過，必須放寬才驗得出它已移除。
            factory.Settings["Auth:RequireHttps"] = "false";
            factory.Settings["Auth:SeedAdminEmail"] = "admin@demo.local";
            factory.Settings["Auth:SeedAdminPassword"] = "AdminDemo123!";
        });
    }

    [Given("初始設定資料庫有一位一般會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task Given一般會員(string email, string password) => this.SeedAsync(email, password, MemberStatus.Active, "member");

    [Given("^初始設定資料庫有一位狀態為 (\\w+) 的會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public Task Given指定狀態會員(MemberStatus status, string email, string password) => this.SeedAsync(email, password, status, "member");

    [Given("初始設定資料庫有一位沒有密碼的會員 \"([^\"]*)\"")]
    public Task Given沒有密碼的會員(string email) => this.SeedAsync(email, null, MemberStatus.Active, "member");

    [Given("以 SQL 將會員 \"([^\"]*)\" 指定為超級管理員")]
    public Task GivenSQL指定管理員(string email) =>
        ExecuteAsync(this.ConnectionString, $"update members set role = 'super_admin' where email = '{email}'");

    [Given("已以啟動權杖建立第一位管理員 \"([^\"]*)\"")]
    public async Task Given已建立管理員(string email)
    {
        await this.PostAsync(this._token, email, StrongPassword);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("資料庫中所有超級管理員被改回一般會員")]
    public Task Given移除管理員() => ExecuteAsync(this.ConnectionString, "update members set role = 'member' where role = 'super_admin'");

    [Given("請求來源 IP 為 \"([^\"]*)\"")]
    public void Given請求來源(string ip) => this._clientIp = ip;

    [Given("會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 在兩台裝置登入")]
    public async Task Given兩台裝置登入(string email, string password)
    {
        for (var device = 0; device < 2; device++)
        {
            var response = await this.LoginAsync(email, password);
            Assert.Equal(200, (int)response.StatusCode);
            var cookie = string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0]));
            this._devices.Add((cookie, "/api/v1/member/profile"));
        }

        await this.AssertDevicesAsync(200);
    }

    [When("查詢初始設定狀態")]
    public async Task When查詢初始設定狀態() => await testBase.SendAndRecordAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/setup"));

    [When("以任意權杖建立第一位管理員 \"([^\"]*)\"")]
    public Task When任意權杖(string email) => this.PostAsync("any-token", email, StrongPassword);

    [When("以權杖 \"([^\"]*)\" 建立第一位管理員 \"([^\"]*)\"")]
    public Task When指定權杖(string token, string email) => this.PostAsync(token, email, StrongPassword);

    [When("以權杖 \"([^\"]*)\" 建立第一位管理員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task When指定權杖與密碼(string token, string email, string password) => this.PostAsync(token, email, password);

    [When("以啟動權杖建立第一位管理員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task When啟動權杖建立(string email, string password) => this.PostAsync(this._token, email, password);

    [When("再次以同一啟動權杖建立第一位管理員 \"([^\"]*)\"")]
    public Task When同一權杖(string email) => this.PostAsync(this._token, email, StrongPassword);

    [When("以重啟前的啟動權杖建立第一位管理員 \"([^\"]*)\"")]
    public Task When重啟前權杖(string email) => this.PostAsync(this._previousToken, email, StrongPassword);

    [When("以啟動權杖建立第一位管理員，Email \"([^\"]*)\"、密碼 \"([^\"]*)\"、確認密碼 \"([^\"]*)\"、顯示名稱 \"([^\"]*)\"")]
    public Task When欄位(string email, string password, string confirm, string name) =>
        this.PostAsync(this._token, email, password, confirm, name);

    [When("^再以錯誤密碼嘗試升級 \"([^\"]*)\" (\\d+) 次$")]
    public async Task When錯誤密碼(string email, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.PostAsync(this._token, email, "Wrong@pass2026!");
        }
    }

    [When("^同時以啟動權杖送出 (\\d+) 個(不同|相同) Email 的建立請求$")]
    public async Task When併發(int count, string kind)
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, count).Select(index => testBase.Client.SendAsync(
            this.SetupRequest(this._token, kind == "相同" ? "same@1111.com.tw" : $"c{index}@1111.com.tw", StrongPassword, StrongPassword, "管理員"))));
        this._statuses.AddRange(responses.Select(response => (int)response.StatusCode));
    }

    [When("^以(啟動權杖|錯誤權杖)、密碼 \"([^\"]*)\" 建立第一位管理員 \"([^\"]*)\" 的請求停在確認需要初始設定之後，期間另一請求以同一 Email 完成建立$")]
    public async Task When落敗請求停住(string token, string password, string email)
    {
        this._gate.Arm();
        var losing = this.PostAsync(token == "啟動權杖" ? this._token : "wrong-token", email, password);
        try
        {
            Assert.Same(this._gate.Held, await Task.WhenAny(this._gate.Held, losing).WaitAsync(TimeSpan.FromSeconds(30)));
            var winning = await testBase.Client.SendAsync(this.SetupRequest(this._token, email, StrongPassword, StrongPassword, "管理員"));
            Assert.Equal(201, (int)winning.StatusCode);
        }
        finally
        {
            this._gate.Release();
        }

        await losing;
    }

    [When("^連續以錯誤權杖送出 (\\d+) 次建立請求$")]
    public async Task When連續錯誤權杖(int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.PostAsync("wrong-token", "intruder@1111.com.tw", StrongPassword);
            this._statuses.Add((int)testBase.LastResponse!.StatusCode);
        }
    }

    [When("建立稽核資料表")]
    public Task When建立稽核資料表() => MigrateAuditLogsAsync(this.ConnectionString);

    [When("重新啟動測試伺服器")]
    public async Task When重新啟動()
    {
        await testBase.StopAsync();
        this._previousToken = this._token;
        await this.StartServerAsync();
    }

    [Then("^初始設定狀態應為(需要|不需要)$")]
    public async Task Then狀態(string expected)
    {
        var body = await LastJsonAsync();
        Assert.Equal(expected == "需要", body.GetProperty("required").GetBoolean());
    }

    [Then("初始設定狀態回應只含 required")]
    public async Task Then只含required()
    {
        var body = await LastJsonAsync();
        Assert.Equal(["required"], body.EnumerateObject().Select(property => property.Name));
    }

    [Then("^初始設定狀態查詢結果(仍為需要|為不需要)$")]
    public async Task Then查詢結果(string expected)
    {
        var body = await testBase.Client.GetFromJsonAsync<JsonElement>("/api/v1/setup");
        Assert.Equal(expected == "仍為需要", body.GetProperty("required").GetBoolean());
    }

    [Then("^應用程式日誌(應|不應)包含啟動權杖$")]
    public void Then日誌(string expected)
    {
        var issued = testBase.Factory.Logs.Where(log => log.Id.Id == SetupTokenEventId).ToList();
        if (expected == "應")
        {
            Assert.Contains(this._token, Assert.Single(issued).Message);
            Assert.True(this._token.Length >= 32);
        }
        else
        {
            Assert.Empty(issued);
        }
    }

    [Then("會員 \"([^\"]*)\" 不應存在")]
    public async Task Then會員不存在(string email)
    {
        await using var db = this.Db();
        Assert.False(await db.Members.AnyAsync(member => member.Email == email));
    }

    [Then("會員 \"([^\"]*)\" 應為 Active、Email 已驗證的超級管理員")]
    public async Task Then為管理員(string email)
    {
        var member = await this.MemberAsync(email);
        Assert.Equal(MemberStatus.Active, member.Status);
        Assert.NotNull(member.EmailVerifiedAt);
        Assert.Equal("super_admin", member.Role);
    }

    [Then("會員 \"([^\"]*)\" 的密碼雜湊與顯示名稱應未改變")]
    public async Task Then未改變(string email)
    {
        var member = await this.MemberAsync(email);
        Assert.Equal(this._seeded[email].PasswordHash, member.PasswordHash);
        Assert.Equal(this._seeded[email].DisplayName, member.DisplayName);
    }

    [Then("^會員 \"([^\"]*)\" 的 Email 驗證時間應符合 (\\w+) 升級規則$")]
    public async Task Then驗證時間(string email, MemberStatus seededStatus)
    {
        var actual = (await this.MemberAsync(email)).EmailVerifiedAt!.Value;
        var expected = seededStatus == MemberStatus.Active ? this._seeded[email].EmailVerifiedAt!.Value : testBase.TimeProvider.GetUtcNow();
        Assert.Equal(expected, actual, TimeSpan.FromMilliseconds(1));
    }

    [Then("會員 \"([^\"]*)\" 的角色應為 \"([^\"]*)\"")]
    public async Task Then角色(string email, string role) => Assert.Equal(role, (await this.MemberAsync(email)).Role);

    [Then("^會員 \"([^\"]*)\" 的登入失敗次數應為 (\\d+)$")]
    public async Task Then失敗次數(string email, int count) => Assert.Equal(count, await LoginThrottleData.FailedCountAsync(testBase.Factory, email));

    [Then("^Email 不分大小寫為 \"([^\"]*)\" 的會員應只有 (\\d+) 位$")]
    public async Task Then不分大小寫(string email, int count)
    {
        await using var db = this.Db();
        Assert.Equal(count, await db.Members.CountAsync(member => member.Email.ToLower() == email));
    }

    [Then("^超級管理員應只有 (\\d+) 位$")]
    public async Task Then管理員數(int count)
    {
        await using var db = this.Db();
        Assert.Equal(count, await db.Members.CountAsync(member => member.Role == "super_admin"));
    }

    [Then("^稽核紀錄應有 (\\d+) 筆$")]
    // 只算管理動作；密碼重新確認打錯另寫 member.login_failed（#113），由 PasswordAudit.feature 驗證。
    public async Task Then稽核數(int count) =>
        Assert.Equal(count, (await this.AuditLogsAsync()).Count(log => log.Action != "member.login_failed"));

    [Then("稽核紀錄應有 1 筆建立第一位管理員 \"([^\"]*)\" 的紀錄，方式為 \"([^\"]*)\"，且不含權杖與密碼")]
    public async Task Then稽核內容(string email, string method)
    {
        var log = Assert.Single(await this.AuditLogsAsync());
        var member = await this.MemberAsync(email);
        Assert.Equal("admin.bootstrap", log.Action);
        Assert.Equal("member", log.TargetType);
        Assert.Equal(member.Id, log.ActorMemberId);
        Assert.Equal(member.Id.ToString(), log.TargetId);
        Assert.Equal(testBase.TimeProvider.GetUtcNow(), log.OccurredAt, TimeSpan.FromMilliseconds(1));
        var details = JsonDocument.Parse(log.DetailsJson!).RootElement;
        Assert.Equal(member.Email, details.GetProperty("email").GetString());
        Assert.Equal(method, details.GetProperty("method").GetString());

        var row = JsonSerializer.Serialize(log);
        Assert.DoesNotContain(this._token, row);
        Assert.DoesNotContain(StrongPassword, row);
    }

    [Then("稽核紀錄的來源 IP 應為 \"([^\"]*)\"")]
    public async Task Then來源IP(string ip) => Assert.Equal(ip, Assert.Single(await this.AuditLogsAsync()).ClientIp);

    [Then("以 Email \"([^\"]*)\" 密碼 \"([^\"]*)\" 可成功登入")]
    public async Task Then可登入(string email, string password) =>
        Assert.Equal(200, (int)(await this.LoginAsync(email, password)).StatusCode);

    [Then("以啟動權杖建立第一位管理員 \"([^\"]*)\" 仍可成功")]
    public async Task Then仍可成功(string email)
    {
        await this.PostAsync(this._token, email, StrongPassword);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
    }

    [Then("^應只有 1 個回應為 201，其餘為 (\\d+)$")]
    public void Then併發結果(int other)
    {
        Assert.Single(this._statuses, status => status == 201);
        Assert.All(this._statuses.Where(status => status != 201), status => Assert.Equal(other, status));
    }

    [Then("^前 (\\d+) 次回應應為 (\\d+)$")]
    public void Then前幾次(int count, int status) => Assert.Equal(Enumerable.Repeat(status, count), this._statuses.Take(count));

    [Then("回應應包含 Retry-After 標頭")]
    public void ThenRetryAfter() => Assert.NotNull(testBase.LastResponse!.Headers.RetryAfter);

    [Then("兩台裝置的登入仍有效")]
    public Task Then裝置有效() => this.AssertDevicesAsync(200);

    [Then("兩台裝置的登入皆已失效")]
    public Task Then裝置失效() => this.AssertDevicesAsync(401);

    [Then("會員 \"([^\"]*)\" 的 SecurityStamp 應已刷新")]
    public async Task Then戳記(string email) => Assert.NotEqual(this._seeded[email].SecurityStamp, (await this.MemberAsync(email)).SecurityStamp);

    [Then("會員 \"([^\"]*)\" 的所有 Session 皆已撤銷")]
    public async Task ThenSession撤銷(string email)
    {
        await using var db = this.Db();
        var member = await this.MemberAsync(email);
        var sessions = await db.Sessions.Where(session => session.MemberId == member.Id).ToListAsync();
        Assert.True(sessions.Count >= 2);
        Assert.All(sessions, session => Assert.NotNull(session.RevokedAt));
    }

    // RecordAsync 已讀過內容；再用 ReadFromJsonAsync 會關閉緩衝串流，改讀字串。
    private async Task<JsonElement> LastJsonAsync() =>
        JsonSerializer.Deserialize<JsonElement>(await testBase.LastResponse!.Content.ReadAsStringAsync());

    internal static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static IdentityApiDbContext IdentityDb(string connectionString) => new(
        new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(connectionString).UseSnakeCaseNamingConvention().Options);

    private static AdminApiDbContext AdminDb(string connectionString) => new(
        new DbContextOptionsBuilder<AdminApiDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options);

    private static async Task MigrateAuditLogsAsync(string connectionString)
    {
        await using var db = AdminDb(connectionString);
        await db.Database.MigrateAsync();
    }

    internal IdentityApiDbContext Db() => IdentityDb(this.ConnectionString);

    // 「沒有任何超級管理員」是全資料庫狀態，每個情境用自己的資料庫。
    private async Task CreateDatabaseAsync(bool withAuditLogs)
    {
        await ExecuteAsync(TestRunHooks.ConnectionString, $"create database {this._databaseName}");
        this._database = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = this._databaseName }.ConnectionString;

        await using var db = this.Db();
        await db.Database.MigrateAsync();

        var oauthOptions = new DbContextOptionsBuilder<AuthServerDbContext>()
            .UseNpgsql(this.ConnectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options;
        await using var oauthDb = new AuthServerDbContext(oauthOptions);
        await oauthDb.Database.MigrateAsync();

        var developerOptions = new DbContextOptionsBuilder<DeveloperApiDbContext>()
            .UseNpgsql(this.ConnectionString, npgsql => npgsql.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var developerDb = new DeveloperApiDbContext(developerOptions);
        await developerDb.Database.MigrateAsync();

        if (withAuditLogs)
        {
            await MigrateAuditLogsAsync(this.ConnectionString);
        }
    }

    private async Task StartServerAsync(Action<IdentityApiWebApplicationFactory>? configure = null)
    {
        await testBase.StartAsync(configure, this.ConnectionString);
        var issued = testBase.Factory.Logs.LastOrDefault(log => log.Id.Id == SetupTokenEventId)?.Message;
        this._token = issued?[(issued.LastIndexOf('：') + 1)..] ?? string.Empty;
    }

    // 伺服器啟動前的種子資料直接用 DbContext 寫入。
    internal async Task SeedAsync(string email, string? password, MemberStatus status, string role, string? authSource = null)
    {
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        var isLdap = authSource is not null ? authSource == AuthSources.Ldap : role == MemberRoles.Employee;
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "原本的名稱",
            Status = status,
            Role = role,
            AuthSource = isLdap ? AuthSources.Ldap : AuthSources.Database,
            LdapEntryUuid = isLdap ? Guid.NewGuid() : null,
            EmailVerifiedAt = status == MemberStatus.Pending ? null : now,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
        };
        member.PasswordHash = isLdap || password is null ? null : new PasswordHasher<Member>().HashPassword(member, password);

        await using var db = this.Db();
        db.Members.Add(member);
        await db.SaveChangesAsync();
        this._seeded[email] = await db.Members.AsNoTracking().SingleAsync(candidate => candidate.Id == member.Id);
    }

    internal async Task<Member> MemberAsync(string email)
    {
        await using var db = this.Db();
        return await db.Members.AsNoTracking().SingleAsync(member => member.Email == email);
    }

    internal async Task<List<admin::AdminApi.Entities.AuditLog>> AuditLogsAsync()
    {
        await using var db = AdminDb(this.ConnectionString);
        return await db.AuditLogs.AsNoTracking().ToListAsync();
    }

    private HttpRequestMessage SetupRequest(string token, string email, string password, string confirm, string displayName)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/setup/admin")
        {
            Content = JsonContent.Create(new { token, email, password, confirmPassword = confirm, displayName }),
        };
        if (this._clientIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", this._clientIp);
        }

        return request;
    }

    private Task PostAsync(string token, string email, string password, string? confirm = null, string displayName = "管理員") =>
        testBase.SendAndRecordAsync(this.SetupRequest(token, email, password, confirm ?? password, displayName));

    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password, returnUrl = (string?)null });

    private async Task AssertDevicesAsync(int status)
    {
        foreach (var (cookie, path) in this._devices)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            Assert.Equal(status, (int)(await testBase.Client.SendAsync(request)).StatusCode);
        }
    }

    // 一次性閘門：Arm 之後第一個「是否已有超級管理員」查詢在取得結果後停住，直到 Release。
    private sealed class SuperAdminQueryGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public Task Held => this._held.Task;

        public void Arm() => this._armed = 1;

        public void Release() => this._release.TrySetResult();

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("'super_admin'", StringComparison.Ordinal) && Interlocked.CompareExchange(ref this._armed, 0, 1) == 1)
            {
                this._held.SetResult();
                await this._release.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
            }

            return result;
        }
    }
}
