extern alias admin;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 管理員指派與撤銷（#111）。每個情境的獨立資料庫、種子會員與稽核查詢沿用 FirstAdminSetupSteps。
[Binding]
public class AdministratorSteps(PostgreSqlTestBase testBase, FirstAdminSetupSteps setup)
{
    private const string Password = "P@ssw0rd2026!";
    private const string WrongPassword = "Wrong@pass2026!";
    private const string BaseUrl = "/api/v1/admin/administrators";

    private readonly Dictionary<string, string> _tokens = [];
    private List<HttpResponseMessage> _responses = [];
    private List<int> _concurrent = [];
    private NpgsqlConnection? _lock;
    private string _heldToken = string.Empty;

    [AfterScenario("administrator-management", "member-suspension", Order = 0)]
    public async Task 放開角色鎖()
    {
        if (this._lock is not null)
        {
            var conn = this._lock;
            this._lock = null;
            await conn.DisposeAsync();
            NpgsqlConnection.ClearPool(conn);
        }
    }

    // ---- 資料 ----

    [Given("有管理員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"")]
    public Task Given管理員(string email, string password) => setup.SeedAsync(email, password, MemberStatus.Active, "admin");

    [Given("有沒有密碼的管理員 \"([^\"]*)\"")]
    public Task Given沒有密碼的管理員(string email) => setup.SeedAsync(email, null, MemberStatus.Active, "admin");

    [Given("會員 \"([^\"]*)\" 的狀態改為 \"([^\"]*)\"")]
    public Task Given狀態(string email, string status) => FirstAdminSetupSteps.ExecuteAsync(
        setup.ConnectionString, $"update members set status = {(int)Enum.Parse<MemberStatus>(status)} where email = '{email}'");

    [Given("管理員 \"([^\"]*)\" 已指派 \"([^\"]*)\"")]
    public async Task Given已指派(string actor, string target)
    {
        await this.When指派或撤銷(actor, Password, "指派", target);
        Assert.Equal(201, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("\"([^\"]*)\" 持有指派前簽發、帶 sid 的 Token")]
    public async Task Given指派前Token(string email) => this._heldToken = await this.TokenAsync(email);

    [Given("\"([^\"]*)\" 持有可使用管理員端點的 Token")]
    public async Task Given可用Token(string email)
    {
        this._heldToken = await this.TokenAsync(email);
        await this.SendAsync(HttpMethod.Get, BaseUrl, this._heldToken);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Given("稽核資料表拒絕新增")]
    public Task Given稽核拒絕新增() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, """
        create function reject_audit() returns trigger language plpgsql as $$ begin raise exception 'audit rejected'; end $$;
        create trigger reject_audit before insert on audit_logs for each row execute function reject_audit();
        """);

    // 延後到 COMMIT 才觸發：稽核已寫入成功，提交直接拋 PostgresException（不會被包成 DbUpdateException）。
    [Given("會員異動在交易提交時被資料庫拒絕")]
    public Task Given提交時失敗() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, """
        create function reject_member_commit() returns trigger language plpgsql as $$ begin raise exception 'member commit rejected'; end $$;
        create constraint trigger reject_member_commit after update of role, status on members
            deferrable initially deferred for each row execute function reject_member_commit();
        """);

    [Given("稽核資料表已不存在")]
    public Task Given稽核表不存在() => FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, "drop table audit_logs");

    [Given("測試持有管理員角色鎖")]
    public async Task Given持有角色鎖()
    {
        this._lock = new NpgsqlConnection(setup.ConnectionString);
        await this._lock.OpenAsync();
        await using var command = new NpgsqlCommand("select pg_advisory_lock(hashtext('administrator-roles'))", this._lock);
        await command.ExecuteNonQueryAsync();
    }

    [Given("^有超級管理員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public async Task Given超級管理員(string email, string password)
    {
        await setup.SeedAsync(email, password, MemberStatus.Active, MemberRoles.SuperAdmin);
        await this.SeedSecondFactorAsync(email);
    }

    [Given("^有沒有密碼的超級管理員 \"([^\"]*)\"$")]
    public async Task Given沒有密碼的超級管理員(string email)
    {
        await setup.SeedAsync(email, null, MemberStatus.Active, MemberRoles.SuperAdmin);
        await this.SeedSecondFactorAsync(email);
    }

    [Given("^會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 與第二因子在兩台裝置登入$")]
    public async Task Given兩台裝置兩步登入(string email, string password)
    {
        for (var device = 0; device < 2; device++)
        {
            setup._devices.Add((await this.LoginWithSecondFactorAsync(email, password), "/api/v1/member/profile"));
        }
    }

    // ---- 操作 ----

    [When("以 (.*) 呼叫管理員端點 \"([^\"]*)\"")]
    public async Task When呼叫端點(string caller, string endpoint)
    {
        var request = endpoint switch
        {
            "清單" => new HttpRequestMessage(HttpMethod.Get, BaseUrl),
            "搜尋" => new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/candidates?email=amy@1111.com.tw"),
            "指派" or "升級" => Change(endpoint, await this.IdAsync("amy@1111.com.tw"), Password),
            "撤銷" or "降級" => Change(endpoint, await this.IdAsync("root@1111.com.tw"), Password),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "未知的端點"),
        };

        const string root = "root@1111.com.tw";
        string? token = null;
        switch (caller)
        {
            case "未帶任何憑證":
                break;
            case "超級管理員的 Session Cookie":
                request.Headers.Add("Cookie", await this.LoginWithSecondFactorAsync(root, Password));
                break;
            case "一般會員的 Access Token":
                token = await this.TokenAsync("amy@1111.com.tw");
                break;
            case "employee 的 Access Token":
                await setup.SeedAsync("employee@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Employee);
                token = await this.TokenAsync("employee@1111.com.tw");
                break;
            case "啟用中 admin 的 Access Token":
                await setup.SeedAsync("admin@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Admin);
                await this.SeedSecondFactorAsync("admin@1111.com.tw");
                token = await this.TokenAsync("admin@1111.com.tw");
                break;
            case "缺少 admin_api 範疇的超級管理員 Token":
                token = await this.TokenAsync(root, scope: "openid profile");
                break;
            case "role 不是 super_admin 的超級管理員 Token":
                token = await this.TokenAsync(root, role: MemberRoles.Admin);
                break;
            case "沒有 sid 的超級管理員 Token":
                token = await this.TokenAsync(root, withSession: false);
                break;
            case "role 為 super_admin 但資料庫已降為 admin 的 Token":
                await setup.SeedAsync("gone@1111.com.tw", Password, MemberStatus.Active, MemberRoles.Admin);
                await this.SeedSecondFactorAsync("gone@1111.com.tw");
                token = await this.TokenAsync("gone@1111.com.tw", role: MemberRoles.SuperAdmin);
                break;
            case "已停權超級管理員的 Token":
                await setup.SeedAsync("suspended@1111.com.tw", Password, MemberStatus.Suspended, MemberRoles.SuperAdmin);
                await this.SeedSecondFactorAsync("suspended@1111.com.tw");
                token = await this.TokenAsync("suspended@1111.com.tw");
                break;
            case "未啟用二階段驗證的超級管理員 Token":
                await setup.SeedAsync("nofactor@1111.com.tw", Password, MemberStatus.Active, MemberRoles.SuperAdmin);
                token = await this.TokenAsync("nofactor@1111.com.tw");
                break;
            case "sub 不是會員識別碼的 Token":
                token = TestJwtIssuer.CreateWithSubject("demo-client", "admin_api", role: MemberRoles.SuperAdmin);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caller), caller, "未知的呼叫者");
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        await testBase.SendAndRecordAsync(request);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 查詢管理員清單$")]
    [When("^超級管理員 \"([^\"]*)\" 持管理 Token 查詢管理員清單$")]
    public async Task When查詢清單(string actor) => await this.SendAsync(HttpMethod.Get, BaseUrl, await this.TokenAsync(actor));

    [When("管理員 \"([^\"]*)\" 以 Email \"([^\"]*)\" 搜尋指派對象")]
    public async Task When搜尋(string actor, string email) =>
        await this.SendAsync(HttpMethod.Get, $"{BaseUrl}/candidates?email={Uri.EscapeDataString(email)}", await this.TokenAsync(actor));

    [When("^(?:超級)?管理員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" (指派|撤銷|升級|降級) \"([^\"]*)\"$")]
    public async Task When指派或撤銷(string actor, string password, string action, string target)
    {
        var request = Change(action, await this.IdAsync(target), password);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        if (setup._clientIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", setup._clientIp);
        }

        await testBase.SendAndRecordAsync(request);
    }

    [When("以指派前的 Token 查詢管理員清單")]
    [When("以該 Token 查詢管理員清單")]
    public Task When持有Token查詢() => this.SendAsync(HttpMethod.Get, BaseUrl, this._heldToken);

    [When("以該 Token 嘗試指派 \"([^\"]*)\"")]
    public async Task When持有Token指派(string target)
    {
        var request = Change("指派", await this.IdAsync(target), Password);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this._heldToken);
        await testBase.SendAndRecordAsync(request);
    }

    [When("^管理員 \"([^\"]*)\" 以錯誤密碼(指派|撤銷) \"([^\"]*)\" (\\d+) 次$")]
    public async Task When連續錯誤密碼(string actor, string action, string target, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.When指派或撤銷(actor, WrongPassword, action, target);
        }
    }

    [When("^連續 (\\d+) 次送出(指派已是管理員的請求|撤銷自己的請求)$")]
    public async Task When連續送出(int times, string kind)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await this.When指派或撤銷("root@1111.com.tw", Password, kind.StartsWith("指派", StringComparison.Ordinal) ? "指派" : "撤銷", "root@1111.com.tw");
            setup._statuses.Add((int)testBase.LastResponse!.StatusCode);
        }
    }

    [When("\"([^\"]*)\" 與 \"([^\"]*)\" 送出互相降級")]
    public async Task When互相降級(string first, string second)
    {
        await this.StartAsync(first, "降級", second);
        await this.StartAsync(second, "降級", first);
    }

    [When("^(?:超級)?管理員 \"([^\"]*)\" 送出(指派|撤銷|升級|降級) \"([^\"]*)\"$")]
    public Task When送出(string actor, string action, string target) => this.StartAsync(actor, action, target);

    [When("^等到 (\\d+) 個請求在等鎖後放開$")]
    public async Task When放開(int waiting)
    {
        await this.WaitForWaitersAsync(waiting);
        await this.ReleaseAsync();
    }

    [When("^(\\d+) 個請求在等鎖時把 \"([^\"]*)\" 改為 admin 後放開$")]
    public async Task When改為admin後放開(int waiting, string email)
    {
        await this.WaitForWaitersAsync(waiting);
        await FirstAdminSetupSteps.ExecuteAsync(setup.ConnectionString, $"update members set role = 'admin' where email = '{email}'");
        await this.ReleaseAsync();
    }

    [When("^管理員 \"([^\"]*)\" 同時送出 (\\d+) 個指派 \"([^\"]*)\" 的請求$")]
    public async Task When併發指派(string actor, int count, string target)
    {
        var token = await this.TokenAsync(actor);
        var id = await this.IdAsync(target);
        var responses = await Task.WhenAll(Enumerable.Range(0, count).Select(_ =>
        {
            var request = Change("指派", id, Password);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return testBase.Client.SendAsync(request);
        }));
        setup._statuses.AddRange(responses.Select(response => (int)response.StatusCode));
    }

    // ---- 驗證 ----

    [Then("回應應為 Problem Details")]
    public void ThenProblemDetails() =>
        Assert.Equal("application/problem+json", testBase.LastResponse!.Content.Headers.ContentType?.MediaType);

    [Then("管理員清單應依序為 \"([^\"]*)\"")]
    public async Task Then清單(string emails) =>
        Assert.Equal(emails.Split('、'), (await this.ItemsAsync()).Select(item => item.GetProperty("email").GetString()));

    [Then("清單中 \"([^\"]*)\" 的 role 應為 \"([^\"]*)\" 且 isAdministrator 為 true")]
    public async Task Then清單角色(string email, string role)
    {
        var item = Assert.Single(await this.ItemsAsync(), candidate => candidate.GetProperty("email").GetString() == email);
        Assert.Equal(role, item.GetProperty("role").GetString());
        Assert.True(item.GetProperty("isAdministrator").GetBoolean());
    }

    [Then("清單每筆只含規格定義的八個欄位")]
    public async Task Then欄位() => Assert.All(await this.ItemsAsync(), item => Assert.Equal(
        ["authSource", "createdAt", "displayName", "email", "isAdministrator", "memberId", "role", "status"],
        item.EnumerateObject().Select(property => property.Name).Order()));

    [Then("^搜尋結果應有 (\\d+) 筆$")]
    public async Task Then筆數(int count) => Assert.Equal(count, (await this.ItemsAsync()).Count);

    [Then("稽核紀錄應有 1 筆 \"([^\"]*)\"，操作者 \"([^\"]*)\"、對象 \"([^\"]*)\"、角色由 \"([^\"]*)\" 變為 \"([^\"]*)\"")]
    public async Task Then稽核(string action, string actor, string target, string before, string after)
    {
        var log = Assert.Single(await setup.AuditLogsAsync());
        var targetMember = await setup.MemberAsync(target);
        Assert.Equal(action, log.Action);
        Assert.Equal("member", log.TargetType);
        Assert.Equal((await setup.MemberAsync(actor)).Id, log.ActorMemberId);
        Assert.Equal(targetMember.Id.ToString(), log.TargetId);
        Assert.Equal(testBase.TimeProvider.GetUtcNow(), log.OccurredAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal(before, JsonDocument.Parse(log.BeforeJson!).RootElement.GetProperty("role").GetString());
        Assert.Equal(after, JsonDocument.Parse(log.AfterJson!).RootElement.GetProperty("role").GetString());
        var details = JsonDocument.Parse(log.DetailsJson!).RootElement;
        Assert.Equal(target, details.GetProperty("email").GetString());
        Assert.True(details.TryGetProperty("authSource", out var authSourceProp), $"稽核 {action} 的 details 缺少 authSource 欄位");
        Assert.Equal(targetMember.AuthSource, authSourceProp.GetString());
    }

    [Then("稽核紀錄不含任何密碼")]
    public async Task Then稽核無密碼() => AssertNoPassword(JsonSerializer.Serialize(await setup.AuditLogsAsync()));

    [Then("應寄給 \"([^\"]*)\" 一封主旨為 \"([^\"]*)\" 的通知信，內文含操作者 \"([^\"]*)\" 與時間")]
    public async Task Then通知信(string to, string subject, string actor)
    {
        var message = Assert.Single(await this.OutboxAsync());
        Assert.Equal(to, message.ToEmail);
        Assert.Equal(subject, message.Subject);
        Assert.Contains(actor, message.Body);
        Assert.Contains(testBase.TimeProvider.GetUtcNow().ToString("yyyy-MM-dd HH:mm"), message.Body);
    }

    [Then("通知信內文不含任何密碼")]
    public async Task Then通知信無密碼() => AssertNoPassword(Assert.Single(await this.OutboxAsync()).Body);

    [Then("不應寄出任何管理員通知信")]
    public async Task Then沒有通知信() => Assert.Empty(await this.OutboxAsync());

    [Then("管理員 \"([^\"]*)\" 的登入仍有效")]
    public async Task Then登入仍有效(string email)
    {
        await this.SendAsync(HttpMethod.Get, BaseUrl, await this.TokenAsync(email));
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [Then("會員 \"([^\"]*)\" 應有 1 筆方式為 \"([^\"]*)\" 的失敗登入紀錄")]
    public async Task Then登入紀錄(string email, string method)
    {
        var member = await setup.MemberAsync(email);
        await using var db = setup.Db();
        var attempt = Assert.Single(await db.LoginAttempts.Where(candidate => candidate.MemberId == member.Id).ToListAsync());
        Assert.Equal(method, attempt.Method);
        Assert.NotNull(attempt.FailureReason);
    }

    [Then("^前 (\\d+) 次回應皆不是 (\\d+)$")]
    public void Then前幾次不是(int count, int status)
    {
        Assert.True(setup._statuses.Count > count);
        Assert.DoesNotContain(status, setup._statuses.Take(count));
    }

    [Then("^啟用中的超級管理員應只有 (\\d+) 位$")]
    public async Task Then啟用中超級管理員(int count)
    {
        await using var db = setup.Db();
        Assert.Equal(count, await db.Members.CountAsync(member => member.Role == MemberRoles.SuperAdmin && member.Status == MemberStatus.Active));
    }

    [Then("兩個回應應為一個 204 與一個 403")]
    public void Then互撤結果() => Assert.Equal([204, 403], this._concurrent.Order());

    [Then("^併行回應應為一個 (\\d+) 與一個 409 \"([^\"]*)\"$")]
    public async Task Then併行結果(int success, string error)
    {
        Assert.Equal(new[] { success, 409 }.Order(), this._concurrent.Order());
        var rejected = Assert.Single(this._responses, response => (int)response.StatusCode == 409);
        Assert.Contains($"/errors/{error}\"", await rejected.Content.ReadAsStringAsync());
    }

    // ---- 輔助 ----

    private static void AssertNoPassword(string text)
    {
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("AQAAAA", text); // ASP.NET Identity 密碼雜湊的固定開頭
    }

    private static HttpRequestMessage Change(string action, Guid memberId, string password) =>
        new(HttpMethod.Post, action switch
        {
            "指派" => BaseUrl,
            "撤銷" => $"{BaseUrl}/revocations",
            "升級" => $"{BaseUrl}/super-admins",
            "降級" => $"{BaseUrl}/super-admins/revocations",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "未知的動作"),
        })
        {
            Content = JsonContent.Create(new { memberId, currentPassword = password }),
        };

    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    // 直接寫入已啟用的 Authenticator；密鑰用受測主機的 Data Protection 加密，兩步登入才解得開。
    private async Task SeedSecondFactorAsync(string email)
    {
        var protector = testBase.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(TwoFactorHandler.SecretPurpose);
        var now = testBase.TimeProvider.GetUtcNow();
        await using var db = setup.Db();
        db.TwoFactorCredentials.Add(new TwoFactorCredential
        {
            MemberId = await this.IdAsync(email), ProtectedSecret = protector.Protect(TotpSecret), CreatedAt = now, EnabledAt = now,
        });
        await db.SaveChangesAsync();
    }

    // 密碼 + Authenticator 兩步登入，回傳 Session Cookie。同一個時間區間的碼只能用一次，故先前進一個區間。
    private async Task<string> LoginWithSecondFactorAsync(string email, string password)
    {
        testBase.TimeProvider.Advance(TimeSpan.FromSeconds(30));
        using var login = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password, returnUrl = (string?)null });
        Assert.Equal(202, (int)login.StatusCode);
        var challengeToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeToken").GetString();
        using var second = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login/two-factor",
            new { challengeToken, code = TotpTestHelper.CodeAt(TotpSecret, testBase.TimeProvider.GetUtcNow()), trustDevice = false });
        Assert.Equal(200, (int)second.StatusCode);
        return second.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
    }

    // 查無會員（ghost）回傳隨機識別碼。
    private async Task<Guid> IdAsync(string email)
    {
        await using var db = setup.Db();
        var member = await db.Members.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Email == email);
        return member?.Id ?? Guid.NewGuid();
    }

    // 合格的管理 Token（role 預設取資料庫現值）；同一組參數沿用同一個。sid 指向資料庫中真的存在的 Session。
    private async Task<string> TokenAsync(string email, string scope = "openid profile admin_api", string? role = null, bool withSession = true)
    {
        if (role is null)
        {
            await using var members = setup.Db();
            role = await members.Members.Where(member => member.Email == email).Select(member => member.Role).SingleAsync();
        }

        var key = $"{email}|{scope}|{role}|{withSession}";
        if (this._tokens.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var memberId = await this.IdAsync(email);
        string? sessionId = null;
        if (withSession)
        {
            var now = testBase.TimeProvider.GetUtcNow();
            var session = new Session { Id = Guid.NewGuid(), MemberId = memberId, CreatedAt = now, LastSeenAt = now };
            await using var db = setup.Db();
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id.ToString();
        }

        return this._tokens[key] = TestJwtIssuer.Create(memberId, scope, sessionId: sessionId, role: role);
    }

    private Task SendAsync(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return testBase.SendAndRecordAsync(request);
    }

    private async Task StartAsync(string actor, string action, string target)
    {
        var request = Change(action, await this.IdAsync(target), Password);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await this.TokenAsync(actor));
        setup.Pending.Add(testBase.Client.SendAsync(request));
    }

    private async Task WaitForWaitersAsync(int expected)
    {
        const string sql = "select count(*) from pg_locks l join pg_database d on d.oid = l.database "
            + "where l.locktype = 'advisory' and not l.granted and d.datname = current_database()";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var command = new NpgsqlCommand(sql, this._lock);
            var waiting = (long)(await command.ExecuteScalarAsync())!;
            if (waiting == expected)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"等鎖的請求應為 {expected}，實際 {waiting}");
            await Task.Delay(50);
        }
    }

    // 放開鎖並收回進行中的回應；最後一個回應記為「目前回應」供共用步驟斷言。
    private async Task ReleaseAsync()
    {
        await this._lock!.DisposeAsync();
        NpgsqlConnection.ClearPool(this._lock);
        this._lock = null;
        var responses = await Task.WhenAll(setup.Pending);
        this._responses = [.. responses];
        this._concurrent = [.. responses.Select(response => (int)response.StatusCode)];
        await testBase.RecordAsync(responses[^1]);
    }

    private async Task<List<JsonElement>> ItemsAsync() =>
        [.. JsonDocument.Parse(await testBase.LastResponse!.Content.ReadAsStringAsync()).RootElement.GetProperty("items").EnumerateArray()];

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var db = setup.Db();
        return await db.OutboxMessages.AsNoTracking()
            .Where(message => message.Subject.Contains("管理員"))
            .ToListAsync();
    }
}
