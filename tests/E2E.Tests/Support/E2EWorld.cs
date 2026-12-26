extern alias identity;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using identity::IdentityApi.Entities;
using identity::IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Reqnroll;

namespace E2E.Tests.Support;

public sealed class Person
{
    public required string Name { get; init; }
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public string Password { get; init; } = E2EWorld.Password;
    public string? Cookie { get; set; }
    public string? Bearer { get; set; }
}

public sealed class SecretInfo(Guid id, string plain)
{
    public Guid Id { get; } = id;
    public string Plain { get; } = plain;
}

public sealed class AppInfo
{
    public required string Name { get; init; }
    public required Guid Id { get; init; }
    public required string ClientId { get; init; }
    public required string Owner { get; init; }
    public string[] RedirectUris { get; set; } = [];
    public string[] Scopes { get; set; } = [];
    public List<SecretInfo> Secrets { get; } = [];
}

// 每個情境一份：三個服務、共用資料庫與時鐘、各角色的登入狀態，以及目前這一輪授權流程的狀態。
public sealed class E2EWorld : IAsyncDisposable
{
    public const string Password = "E2E@Passw0rd1";
    public const string ConsentUrl = "https://member.1111.com.tw/oauth/consent";

    private readonly string _keyDirectory = Directory.CreateTempSubdirectory("e2e-keys-").FullName;
    private IdentityFactory? _identity;
    private DeveloperFactory? _developer;
    private AdminFactory? _admin;

    public IdentityApi.Tests.Support.FakeOidcProvider FakeIdp { get; } = new();

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    public HttpClient IdentityClient { get; private set; } = null!;
    public HttpClient DeveloperClient { get; private set; } = null!;
    public HttpClient AdminClient { get; private set; } = null!;

    public Dictionary<string, Person> People { get; } = [];
    public Dictionary<string, AppInfo> Apps { get; } = [];
    public Dictionary<string, string> EmailAliases { get; } = [];

    public HttpResponseMessage LastResponse { get; private set; } = null!;
    public string LastBody { get; private set; } = string.Empty;

    // 目前這一輪授權流程。
    public Flow Flow { get; set; } = new();

    public bool Started => this._identity is not null;

    public void Start(string? connectionString = null)
    {
        if (this.Started)
        {
            return;
        }

        var connection = connectionString ?? TestRunHooks.ConnectionString;
        // 先啟動 identity-api：它會產生簽章金鑰，另外兩個服務再用同一個目錄載入同一把金鑰。
        this._identity = new IdentityFactory(connection, this._keyDirectory, this.Time, this.FakeIdp);
        this.IdentityClient = this._identity.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        this._developer = new DeveloperFactory(connection, this._keyDirectory, this.Time);
        this.DeveloperClient = this._developer.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        this._admin = new AdminFactory(connection, this._keyDirectory, this.Time);
        this.AdminClient = this._admin.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public async Task<Person> SeedMemberAsync(string name, string? email, string displayName, string role, bool emailVerified)
    {
        var actualEmail = $"{Guid.NewGuid():N}.{email ?? $"{name.ToLowerInvariant()}@example.com"}";
        if (email is not null)
        {
            this.EmailAliases[email] = actualEmail;
        }

        using var scope = this._identity!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        var member = new Member
        {
            Id = Guid.NewGuid(),
            Email = actualEmail,
            DisplayName = displayName,
            PasswordHash = string.Empty,
            Status = MemberStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Role = role,
            EmailVerifiedAt = emailVerified ? this.Time.GetUtcNow() : null,
            CreatedAt = this.Time.GetUtcNow(),
        };
        member.PasswordHash = hasher.HashPassword(member, Password);
        db.Members.Add(member);
        await db.SaveChangesAsync();

        var person = new Person { Name = name, Id = member.Id, Email = actualEmail };
        this.People[name] = person;
        return person;
    }

    // 以啟動權杖走初始設定 API 建立第一位管理員（#107）。
    public async Task BootstrapAdminAsync(string name)
    {
        var token = this._identity!.Services.GetRequiredService<identity::IdentityApi.Security.SetupToken>().Value;
        var email = $"{name.ToLowerInvariant()}@example.com";
        var response = await this.SendAsync(this.IdentityClient, HttpMethod.Post, "/api/v1/setup/admin",
            json: new { token, email, password = Password, confirmPassword = Password, displayName = name });
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        this.People[name] = new Person { Name = name, Id = this.Json().GetProperty("memberId").GetGuid(), Email = email };
    }

    // 社群登入：瀏覽器走發起 → 提供者同意 → 回呼；回傳回呼的回應與取得的 Session Cookie（瀏覽器端的關聯 Cookie 自行攜帶）。
    public async Task<HttpResponseMessage> SocialLoginAsync(string provider, string? returnUrl, bool consent = true)
    {
        var path = $"/api/v1/auth/external/{provider}/login" + (returnUrl is null ? string.Empty : $"?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var start = await this.SendAsync(this.IdentityClient, HttpMethod.Get, path);
        Assert.Equal(302, (int)start.StatusCode);
        var cookies = CookiePairs(start);
        var callback = this.FakeIdp.Authorize(start.Headers.Location!, consent);
        return await this.SendAsync(this.IdentityClient, HttpMethod.Get, callback.PathAndQuery, cookie: cookies);
    }

    public static string CookiePairs(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? string.Join("; ", values.Select(value => value.Split(';')[0])) : string.Empty;

    public async Task<Person> RegisterSocialMemberAsync(string name, string email, string cookie)
    {
        using var scope = this._identity!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(candidate => candidate.Email == email);
        var person = new Person { Name = name, Id = member.Id, Email = email, Cookie = cookie };
        this.People[name] = person;
        return person;
    }

    // 推進假時鐘讓 worker 輪詢；最多 50 次（假時間 250 秒，小於 Access Token 的 15 分鐘）。
    public async Task<RecordingEmailSender.SentEmail> WaitForEmailAsync(Func<RecordingEmailSender.SentEmail, bool> match)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (RecordingEmailSender.Sent.FirstOrDefault(match) is { } mail)
            {
                return mail;
            }

            this.Time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException("identity-api 的 worker 沒有寄出符合條件的信");
    }

    public string ResolveEmail(string email) => this.EmailAliases.GetValueOrDefault(email, email);

    // 真實登入：以會員中心登入端點取得 Session Cookie。
    public async Task LoginAsync(Person person)
    {
        var response = await this.IdentityClient.PostAsJsonAsync(
            "/api/v1/auth/login", new { email = person.Email, password = person.Password, returnUrl = (string?)null });
        Assert.True(response.IsSuccessStatusCode, $"登入失敗 {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync()}");
        person.Cookie = string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0]));
    }

    // 第一方 SPA（developer-web、admin-web）走真實的授權碼 + PKCE 流程取得 Access Token。
    public async Task<string> FirstPartyTokenAsync(Person person, string clientId, string redirectUri, string scope)
    {
        var verifier = NewVerifier();
        var authorize = await this.AuthorizeAsync(person, clientId, redirectUri, scope, verifier, "first-party-state");
        Assert.Equal(System.Net.HttpStatusCode.Found, authorize.StatusCode);
        var code = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code), $"第一方授權沒有核發 code：{authorize.Headers.Location}");

        var token = await this.PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier,
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, token.StatusCode);
        return JsonDocument.Parse(this.LastBody).RootElement.GetProperty("access_token").GetString()!;
    }

    public Task<HttpResponseMessage> AuthorizeAsync(
        Person person, string clientId, string redirectUri, string scope, string verifier, string state, string? prompt = null)
    {
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = scope,
            ["state"] = state,
            ["code_challenge"] = Challenge(verifier),
            ["code_challenge_method"] = "S256",
            ["prompt"] = prompt,
        };
        return this.SendAsync(this.IdentityClient, HttpMethod.Get, QueryHelpers.AddQueryString("/connect/authorize", query), cookie: person.Cookie);
    }

    public async Task<HttpResponseMessage> PostTokenAsync(Dictionary<string, string> form)
    {
        this.LastResponse = await this.IdentityClient.PostAsync("/connect/token", new FormUrlEncodedContent(form));
        this.LastBody = await this.LastResponse.Content.ReadAsStringAsync();
        return this.LastResponse;
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, string? bearer = null, string? cookie = null, object? json = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        request.Content = json is not null ? JsonContent.Create(json) : content;
        this.LastResponse = await client.SendAsync(request);
        this.LastBody = await this.LastResponse.Content.ReadAsStringAsync();
        return this.LastResponse;
    }

    public JsonElement Json() => JsonDocument.Parse(this.LastBody).RootElement.Clone();

    public static string NewVerifier() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Challenge(string verifier) => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public async ValueTask DisposeAsync()
    {
        this.IdentityClient?.Dispose();
        this.DeveloperClient?.Dispose();
        this.AdminClient?.Dispose();
        if (this._identity is not null) { await this._identity.DisposeAsync(); }
        if (this._developer is not null) { await this._developer.DisposeAsync(); }
        if (this._admin is not null) { await this._admin.DisposeAsync(); }
        Directory.Delete(this._keyDirectory, recursive: true);
    }
}

// 一輪第三方授權流程的暫存狀態。
public sealed class Flow
{
    public string Verifier { get; set; } = E2EWorld.NewVerifier();
    public string State { get; } = "state-" + Guid.NewGuid().ToString("N")[..8];
    public Person? Member { get; set; }
    public AppInfo? App { get; set; }
    public string RedirectUri { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public Uri? Location { get; set; }
    public string? ConsentId { get; set; }
    public string? Code { get; set; }
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
}

[Binding]
public sealed class WorldHooks(E2EWorld world)
{
    [AfterScenario]
    public async Task AfterScenario() => await world.DisposeAsync();
}
