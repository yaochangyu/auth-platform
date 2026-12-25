using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OAuth;

[Binding]
public class AuthorizeSteps(AuthServerTestBase testBase)
{
    // members 有 Email 唯一索引（真實 schema），各會員用自己的 Id 組出不同信箱。
    public static string MemberEmailOf(Guid memberId) => $"{memberId:N}@member.example.com";
    public const string MemberDisplayName = "測試會員";

    // 測試會員：建立於 2026-01-01，Email 驗證於 2026-01-02 03:04:05；updated_at 取兩者較晚者。
    public static readonly DateTimeOffset MemberCreatedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset MemberUpdatedAt = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    // 測試中動態建立的 Client（例如 Secret 輪替）統一使用這組回呼網址。
    public static string RedirectUriOf(string clientId) =>
        RedirectUris.GetValueOrDefault(clientId, "https://demo-backend.1111.com.tw/callback");

    public const string Verifier = "test-code-verifier-with-enough-entropy-1234567890";

    private const string State = "state-12345";
    public static readonly Dictionary<string, string> RedirectUris = new()
    {
        ["member-web-spa"] = "https://member.1111.com.tw/oauth/callback",
        ["native-mobile-app"] = "https://app.1111.com.tw/oauth/callback",
        ["demo-third-party-app"] = "https://demo.1111.com.tw/callback",
        ["demo-confidential-app"] = "https://demo-backend.1111.com.tw/callback",
        ["developer-web"] = "https://developer.1111.com.tw/oauth/callback",
        ["admin-web"] = "https://admin.1111.com.tw/oauth/callback",
    };

    private Guid _memberId = Guid.NewGuid();
    private Guid _sessionId;

    private Guid _otherDeviceSessionId;
    private bool _usingOtherDevice;

    // 目前使用中的裝置（預設第一台）所持有的 Session。
    public Guid SessionId => this._usingOtherDevice ? this._otherDeviceSessionId : this._sessionId;
    private string? _cookie;
    private string? _otherDeviceCookie;
    private DateTimeOffset _lastSeenBefore;
    private string _requestUrl = string.Empty;
    private Uri? _location;

    public Guid MemberId => this._memberId;

    public void SetMemberId(Guid memberId) => this._memberId = memberId;

    public string? Cookie => this._cookie;

    // 讓其他步驟類別以指定瀏覽器的 Cookie 發起授權請求。
    public void UseCookie(string cookie) => this._cookie = cookie;

    // 走真實的登入 API：Cookie 帶有簽發時間，Session 由產品程式建立。
    [Given("該會員重新登入")]
    public async Task Given重新登入()
    {
        const string password = "P@ssw0rd2026!";
        using var scope = testBase.Factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        await this.ExecuteAsync("update members set password_hash = @hash where id = @id",
            ("hash", hasher.HashPassword(null!, password)), ("id", this._memberId));
        var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(MemberEmailOf(this._memberId), password, null));
        Assert.Equal(200, (int)response.StatusCode);
        this._cookie = response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        this._usingOtherDevice = false;
        var options = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = options.TicketDataFormat.Unprotect(this._cookie[(options.Cookie.Name!.Length + 1)..])!;
        this._sessionId = Guid.Parse(ticket.Principal.FindFirstValue("session_id")!);
    }

    public Uri? Location => this._location;
    private string _redirectUri = string.Empty;
    private string _body = string.Empty;

    [Given("會員已登入且持有有效的主網域 Session Cookie")]
    public async Task Given會員已登入()
    {
        this._cookie = await this.CreateSessionCookieAsync(this._memberId);
    }

    // 同一會員可建立多台裝置的 Cookie，每次建立一筆新的 Session；sessionId 回傳給需要撤銷或調整該 Session 的步驟。
    public async Task<string> CreateSessionCookieAsync(Guid memberId)
    {
        var (cookie, sessionId) = await this.CreateSessionCookieWithIdAsync(memberId);
        if (memberId == this._memberId)
        {
            this._sessionId = sessionId;
        }

        return cookie;
    }

    // 同一會員的另一台裝置，不改變「目前 Session」。
    public async Task<string> CreateSessionCookieWithoutSwitchingAsync() => (await this.CreateSessionCookieWithIdAsync(this._memberId)).Cookie;

    private async Task<(string Cookie, Guid SessionId)> CreateSessionCookieWithIdAsync(Guid memberId)
    {
        await this.SetSecurityStampAsync(memberId, insert: true, "stamp-1");
        var sessionId = await this.InsertSessionAsync(memberId);
        return (this.ProtectCookie(memberId, sessionId), sessionId);
    }

    private async Task<Guid> InsertSessionAsync(Guid memberId)
    {
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        var sessionId = Guid.NewGuid();
        await this.ExecuteAsync(
            "insert into sessions (id, member_id, created_at, last_seen_at) values (@id, @member, @now, @now)",
            ("id", sessionId), ("member", memberId), ("now", now));
        return sessionId;
    }

    private string ProtectCookie(Guid memberId, Guid? sessionId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, memberId.ToString()),
            new(ClaimTypes.Email, MemberEmailOf(memberId)),
            new(ClaimTypes.Name, MemberDisplayName),
            new("security_stamp", "stamp-1"),
        };
        if (sessionId is not null)
        {
            claims.Add(new Claim("session_id", sessionId.Value.ToString()));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

        // 以 Auth Server 自己的 Cookie 設定加密，等同 identity-api 以共用 Data Protection 金鑰簽發的 Session Cookie。
        var options = testBase.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), CookieAuthenticationDefaults.AuthenticationScheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    [Given("該會員的 Session 已被撤銷")]
    [Given("該會員第一台裝置的 Session 已被撤銷")]
    public Task Given該會員的Session已被撤銷() =>
        this.UpdateSessionAsync("revoked_at = @now", ("now", testBase.Factory.TimeProvider.GetUtcNow()));

    [Given("該會員的 Session 最後活動時間為 (.+)前")]
    public async Task Given最後活動時間為(string age)
    {
        var lastSeen = testBase.Factory.TimeProvider.GetUtcNow() - ParseAge(age);
        await this.UpdateSessionAsync("last_seen_at = @lastSeen", ("lastSeen", lastSeen));
        this._lastSeenBefore = await this.ReadLastSeenAsync();
    }

    [Given("該會員的 Session 建立於 (.+)前，且最後活動時間為 (.+)前")]
    public Task Given建立於且最後活動時間為(string createdAge, string lastSeenAge)
    {
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        return this.UpdateSessionAsync(
            "created_at = @created, last_seen_at = @lastSeen",
            ("created", now - ParseAge(createdAge)), ("lastSeen", now - ParseAge(lastSeenAge)));
    }

    [Given("會員持有不含 Session 識別碼、其餘（含目前 Security Stamp）皆有效的舊格式 Session Cookie")]
    public async Task Given舊格式Cookie()
    {
        // 會員與一筆有效 Session 都存在，Cookie 唯一的差異就是缺少 session_id claim。
        await this.SetSecurityStampAsync(this._memberId, insert: true, "stamp-1");
        this._sessionId = await this.InsertSessionAsync(this._memberId);
        this._cookie = this.ProtectCookie(this._memberId, sessionId: null);
    }

    [Given("會員持有他人 Session 識別碼的 Session Cookie")]
    public async Task Given他人SessionCookie()
    {
        await this.SetSecurityStampAsync(this._memberId, insert: true, "stamp-1");
        var otherMemberId = Guid.NewGuid();
        await this.SetSecurityStampAsync(otherMemberId, insert: true, "stamp-1");
        var othersSessionId = await this.InsertSessionAsync(otherMemberId);
        this._cookie = this.ProtectCookie(this._memberId, othersSessionId);
    }

    [Given("會員持有查無對應 Session 的 Session Cookie")]
    public async Task Given查無Session的Cookie()
    {
        await this.SetSecurityStampAsync(this._memberId, insert: true, "stamp-1");
        this._cookie = this.ProtectCookie(this._memberId, Guid.NewGuid());
    }

    [Given("該會員另有一台裝置持有另一組有效的 Session Cookie")]
    public async Task Given另一台裝置()
    {
        (this._otherDeviceCookie, this._otherDeviceSessionId) = await this.CreateSessionCookieWithIdAsync(this._memberId);
    }

    [Given("會員改用另一台裝置的 Session Cookie")]
    public void Given改用另一台裝置()
    {
        this._cookie = this._otherDeviceCookie;
        this._usingOtherDevice = true;
    }

    [Given("該會員第二台裝置的 Session 已被撤銷")]
    public Task Given第二台撤銷() =>
        this.UpdateSessionAsync("revoked_at = @now", this._otherDeviceSessionId, ("now", testBase.Factory.TimeProvider.GetUtcNow()));

    [Then("該會員 Session 的最後活動時間應維持不變")]
    public async Task Then最後活動時間不變() => Assert.Equal(this._lastSeenBefore, await this.ReadLastSeenAsync());

    [Then("該會員 Session 的最後活動時間應已更新")]
    public async Task Then最後活動時間已更新() => Assert.True(await this.ReadLastSeenAsync() > this._lastSeenBefore);

    [Given("該會員的 Security Stamp 已被更新")]
    public Task Given該會員的SecurityStamp已被更新() => this.SetSecurityStampAsync(this._memberId, insert: false, "stamp-2");

    [When("以 Client \"(.*)\" 及合法的 PKCE 參數發起授權請求")]
    [When("再次以 Client \"(.*)\" 及合法的 PKCE 參數發起授權請求")]
    public Task When合法Pkce(string clientId) => this.AuthorizeAsync(clientId, Challenge(), "S256", RedirectUriOf(clientId));

    [When("以 Client \"(.*)\" 及合法的 PKCE 參數並帶 prompt=none 發起授權請求")]
    public Task When帶PromptNone(string clientId) => this.AuthorizeAsync(clientId, Challenge(), "S256", RedirectUriOf(clientId), "none");

    [When("以 Client \"(.*)\" 及合法的 PKCE 參數並要求範疇 \"(.*)\" 發起授權請求")]
    public Task When要求指定範疇(string clientId, string scopes) =>
        this.AuthorizeAsync(clientId, Challenge(), "S256", RedirectUriOf(clientId), scope: scopes.Replace('、', ' '));

    [When("以 Client \"(.*)\" 發起授權請求且 未提供 code_challenge")]
    public Task When未提供Challenge(string clientId) => this.AuthorizeAsync(clientId, null, null, RedirectUriOf(clientId));

    [When("以 Client \"(.*)\" 發起授權請求且 code_challenge_method 為 plain")]
    public Task WhenPlain(string clientId) => this.AuthorizeAsync(clientId, Challenge(), "plain", RedirectUriOf(clientId));

    [When("以 Client \"(.*)\" 發起授權請求且 未提供 code_challenge_method")]
    public Task When未提供Method(string clientId) => this.AuthorizeAsync(clientId, Challenge(), null, RedirectUriOf(clientId));

    [When("以 Client \"(.*)\" 發起授權請求且 redirect_uri 為未登記的網址")]
    public Task When未登記RedirectUri(string clientId) =>
        this.AuthorizeAsync(clientId, Challenge(), "S256", "https://evil.example.com/callback");

    [Then("重定向目標應為該 Client 已登記的 redirect_uri")]
    public void Then重定向至RedirectUri() =>
        Assert.Equal(this._redirectUri, this._location!.GetLeftPart(UriPartial.Path));

    [Then("重定向網址應帶有 Authorization Code 與原始 state")]
    public void Then帶有CodeAndState()
    {
        var query = QueryHelpers.ParseQuery(this._location!.Query);
        Assert.False(string.IsNullOrEmpty(query["code"]));
        Assert.Equal(State, query["state"]);
    }

    [Then("重定向網址不應帶有 Authorization Code")]
    public void Then不應帶有Code() => Assert.False(QueryHelpers.ParseQuery(this._location!.Query).ContainsKey("code"));

    [Then("重定向網址的 error 參數應為 \"(.*)\"")]
    public void ThenError參數(string expected) =>
        Assert.Equal(expected, QueryHelpers.ParseQuery(this._location!.Query)["error"]);

    [Then("重定向目標應為會員登入頁 \"(.*)\"")]
    public void Then重定向至登入頁(string loginUrl) => Assert.Equal(loginUrl, this._location!.GetLeftPart(UriPartial.Path));

    [Then("returnUrl 應為原始的授權請求網址")]
    public void ThenReturnUrl() =>
        Assert.Equal(this._requestUrl, QueryHelpers.ParseQuery(this._location!.Query)["returnUrl"]);

    [Then("回應內容應包含錯誤碼 \"(.*)\"")]
    public void Then回應內容應包含錯誤碼(string error) => Assert.Contains(error, this._body);

    [Then("回應不應包含 Location 標頭")]
    public void Then無Location() => Assert.Null(testBase.LastResponse!.Headers.Location);

    // 讓其他步驟類別發出的授權請求也能沿用本類別的重定向斷言。
    public void Observe(Uri? location, string redirectUri)
    {
        this._location = location;
        this._redirectUri = redirectUri;
    }

    public async Task AuthorizeAsync(string clientId, string? challenge, string? method, string redirectUri, string? prompt = null, string scope = "openid profile email")
    {
        this._redirectUri = redirectUri;
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = scope,
            ["state"] = State,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = method,
            ["prompt"] = prompt,
        };
        var url = QueryHelpers.AddQueryString("/connect/authorize", query.Where(pair => pair.Value is not null));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (this._cookie is not null)
        {
            request.Headers.Add("Cookie", this._cookie);
        }

        testBase.LastResponse = await testBase.Client.SendAsync(request);
        this._requestUrl = new Uri(testBase.Client.BaseAddress!, url).AbsoluteUri;
        this._location = testBase.LastResponse.Headers.Location;
        this._body = await testBase.LastResponse.Content.ReadAsStringAsync();
    }

    public static string Challenge() =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    // 例如「14 天又 1 分鐘」、「13 天 23 小時 59 分鐘」。
    private static TimeSpan ParseAge(string text)
    {
        var total = TimeSpan.Zero;
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, @"(\d+) ?(天|小時|分鐘)"))
        {
            var value = int.Parse(match.Groups[1].Value);
            total += match.Groups[2].Value switch
            {
                "天" => TimeSpan.FromDays(value),
                "小時" => TimeSpan.FromHours(value),
                _ => TimeSpan.FromMinutes(value),
            };
        }

        return total;
    }

    // 更新必須剛好命中 1 筆，避免撤銷或調整時間的步驟默默沒有作用而讓「拒絕」類情境假綠。
    private Task UpdateSessionAsync(string setClause, params (string Name, object Value)[] parameters) =>
        this.UpdateSessionAsync(setClause, this._sessionId, parameters);

    private async Task UpdateSessionAsync(string setClause, Guid sessionId, params (string Name, object Value)[] parameters)
    {
        var rows = await this.ExecuteAsync(
            $"update sessions set {setClause} where id = @id",
            [.. parameters, ("id", sessionId)]);
        Assert.Equal(1, rows);
    }

    private async Task<DateTimeOffset> ReadLastSeenAsync()
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select last_seen_at from sessions where id = @id";
        command.Parameters.AddWithValue("id", this._sessionId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    private async Task<int> ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private async Task SetSecurityStampAsync(Guid memberId, bool insert, string stamp)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = insert
            ? "insert into members (id, security_stamp, email, display_name, email_verified_at, created_at, password_hash, password_changed_at, status) values (@id, @stamp, @email, @name, @verifiedAt, @createdAt, 'x', @changedAt, 1) on conflict (id) do nothing"
            : "update members set security_stamp = @stamp where id = @id";
        command.Parameters.AddWithValue("id", memberId);
        command.Parameters.AddWithValue("stamp", stamp);
        if (insert)
        {
            command.Parameters.AddWithValue("email", MemberEmailOf(memberId));
            command.Parameters.AddWithValue("name", MemberDisplayName);
            command.Parameters.AddWithValue("verifiedAt", MemberUpdatedAt);
            command.Parameters.AddWithValue("createdAt", MemberCreatedAt);
            // 建立時間固定在過去；密碼起算點用現在，既有情境才不會被密碼到期擋下（#113）。
            command.Parameters.AddWithValue("changedAt", testBase.Factory.TimeProvider.GetUtcNow());
        }
        await command.ExecuteNonQueryAsync();
    }
}
