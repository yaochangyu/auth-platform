extern alias identity;

using identity::IdentityApi.Entities;
using identity::IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AdminApi.Tests.Support;

public class AdminApiTestBase
{
    private readonly Dictionary<string, Guid> _members = [];
    private AdminApiWebApplicationFactory? _factory;

    public HttpClient Client { get; private set; } = null!;

    public AdminApiWebApplicationFactory Factory => this._factory!;

    public HttpResponseMessage? LastResponse { get; private set; }

    public JsonElement LastBody { get; private set; }

    public string? RecordedReviewVersion { get; set; }

    // 專案名稱 -> (Id, ClientId)，讓不同步驟類別都能以名稱引用情境中建立的專案。
    public Dictionary<string, (Guid Id, string ClientId)> Applications { get; } = [];

    // 每個情境的成員 Guid 各自產生，避免平行情境共用資料庫時互相干擾。
    public Guid MemberId(string name)
    {
        if (!this._members.TryGetValue(name, out var id))
        {
            this._members[name] = id = Guid.NewGuid();
        }

        return id;
    }

    private readonly Dictionary<string, Guid> _sessions = [];
    private readonly Dictionary<string, string> _roles = [];
    private readonly Dictionary<string, string> _tokens = [];

    // 同一情境內沿用同一個 Token，才驗得出「未過期的 Token 立即失效」。
    public string AdminToken(string name)
    {
        if (!this._tokens.TryGetValue(name, out var token))
        {
            var sessionId = this.SeedAdministrator(name);
            this._tokens[name] = token = TestJwtIssuer.Create(this.MemberId(name).ToString(), role: this._roles[name], sessionId: sessionId);
        }

        return token;
    }

    public void SeedSecondFactor(string name, bool emailOtp)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        if (emailOtp)
        {
            dbContext.EmailOtpFactors.Add(new EmailOtpFactor { MemberId = memberId, EnabledAt = DateTimeOffset.UtcNow });
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            dbContext.TwoFactorCredentials.Add(new TwoFactorCredential { MemberId = memberId, ProtectedSecret = "x", CreatedAt = now, EnabledAt = now });
        }

        dbContext.SaveChanges();
    }

    public void RemoveSecondFactors(string name)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        var removed = dbContext.TwoFactorCredentials.Where(credential => credential.MemberId == memberId).ExecuteDelete()
            + dbContext.EmailOtpFactors.Where(factor => factor.MemberId == memberId).ExecuteDelete();
        Assert.True(removed > 0);
    }

    // 在資料庫建立啟用中的管理員與一個有效 Session（已建立過就沿用），回傳 Session 識別碼。
    public Guid SeedAdministrator(string name, string role = "admin")
    {
        if (this._sessions.TryGetValue(name, out var existing))
        {
            return existing;
        }

        var memberId = this.MemberId(name);
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        using var dbContext = Members();
        dbContext.Members.Add(new Member
        {
            Id = memberId,
            Email = $"{memberId:N}@admin.test",
            DisplayName = name,
            Status = MemberStatus.Active,
            Role = role,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
        });
        dbContext.Sessions.Add(new Session { Id = sessionId, MemberId = memberId, CreatedAt = now, LastSeenAt = now });
        dbContext.SaveChanges();
        this._roles[name] = role;
        return this._sessions[name] = sessionId;
    }

    public void SeedMember(string name, string email, string authSource)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        dbContext.Members.Add(new Member
        {
            Id = memberId,
            Email = email,
            DisplayName = name,
            Status = MemberStatus.Active,
            Role = authSource == "ldap" ? "employee" : "member",
            AuthSource = authSource,
            LdapEntryUuid = authSource == "ldap" ? Guid.NewGuid() : null,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        dbContext.SaveChanges();
    }

    public void ChangeAdministrator(string name, string change)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        var members = dbContext.Members.Where(member => member.Id == memberId);
        var sessions = dbContext.Sessions.Where(session => session.MemberId == memberId);
        switch (change)
        {
            case "已被撤銷":
                members.ExecuteUpdate(setters => setters.SetProperty(member => member.Role, "member"));
                break;
            case "已被停權":
                members.ExecuteUpdate(setters => setters.SetProperty(member => member.Status, MemberStatus.Suspended));
                break;
            case "的會員資料不存在":
                members.ExecuteDelete();
                break;
            case "的 Session 已撤銷":
            case "已被撤銷 Session 後又重新指派": // 重新指派後角色仍是 admin，只剩 Session 擋得住舊 Token。
                sessions.ExecuteUpdate(setters => setters.SetProperty(session => session.RevokedAt, DateTimeOffset.UtcNow));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "未知的異動");
        }
    }

    public void EnsureMember(string name, MemberStatus status)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        if (dbContext.Members.Any(m => m.Id == memberId))
        {
            return;
        }

        dbContext.Members.Add(new Member
        {
            Id = memberId,
            Email = $"{memberId:N}@member.test",
            DisplayName = name,
            Status = status,
            Role = "member",
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        dbContext.SaveChanges();
    }

    public void SetMemberStatus(string name, MemberStatus status)
    {
        var memberId = this.MemberId(name);
        using var dbContext = Members();
        dbContext.Members.Where(m => m.Id == memberId).ExecuteUpdate(s => s.SetProperty(m => m.Status, status));
    }

    private static IdentityApiDbContext Members() => new(
        new DbContextOptionsBuilder<IdentityApiDbContext>().UseNpgsql(TestRunHooks.ConnectionString).UseSnakeCaseNamingConvention().Options);

    // 資料庫由所有情境共用；以本情境唯一且不走動的假時間辨認自己寫入的列（created_at 取自 admin-api 的 TimeProvider）。
    public List<OutboxMessage> OutboxMessages()
    {
        var now = this.Factory.TimeProvider.GetUtcNow();
        using var dbContext = Members();
        return [.. dbContext.OutboxMessages.Where(message => message.CreatedAt == now)];
    }

    public void Start(int? smtpPort = null, int smtpTimeoutMs = 2000)
    {
        this._factory = new AdminApiWebApplicationFactory(TestRunHooks.ConnectionString, smtpPort, smtpTimeoutMs);
        this.Client = this._factory.CreateClient();
    }

    public async Task SendAsync(HttpMethod method, string url, string? token, object? body = null, IDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Add(name, value);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        this.LastResponse = await this.Client.SendAsync(request);
        var text = await this.LastResponse.Content.ReadAsStringAsync();
        this.LastBody = text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    public async Task<string?> TryGetReviewVersionAsync(string admin, string project)
    {
        if (!this.Applications.TryGetValue(project, out var app))
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/admin/applications/{app.Id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this.AdminToken(admin));
        using var response = await this.Client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var text = await response.Content.ReadAsStringAsync();
        if (text.Length == 0)
        {
            return null;
        }

        var body = JsonSerializer.Deserialize<JsonElement>(text);
        return body.TryGetProperty("reviewVersion", out var prop) ? prop.GetString() : null;
    }

    public async Task StopAsync()
    {
        this.Client?.Dispose();

        if (this._factory is not null)
        {
            await this._factory.DisposeAsync();
            this._factory = null;
        }
    }
}
