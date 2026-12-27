using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Sms;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 顯示名稱編輯與 Email 變更共用的步驟。
// 資料庫由整個測試回合共用，所以 Gherkin 裡寫的 Email 都會加上「每個情境獨有」的後綴（Alias），
// 避免前一個情境留下的會員、Outbox、權杖影響下一個情境（資料庫是整個測試回合共用）。
[Binding]
public partial class IdentityEditSteps(PostgreSqlTestBase testBase)
{
    private const string ConfirmationSubject = "請確認您的新 Email";
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly Dictionary<string, string> _cookieByEmail = new();
    private readonly Dictionary<string, string> _tokenByRecipient = new();
    private readonly Dictionary<string, string> _tokenByMember = new();
    private readonly HashSet<Guid> _seenMailIds = [];
    private string _lastMailBody = string.Empty;
    private string _lastRawBody = string.Empty;
    private string _lastToken = string.Empty;
    private string _resetToken = string.Empty;

    private readonly Dictionary<string, string> _otpByPhone = new();

    // 手機號碼同樣每個情境加上獨有的變化，避免共用資料庫的唯一索引互相衝突；非 09 開頭 10 碼的原樣保留。
    private string P(string phone) =>
        phone.Length == 10 && phone.StartsWith("09", StringComparison.Ordinal)
            ? "09" + (BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(this._suffix + phone))) % 100_000_000).ToString("D8")
            : phone;

    internal string A(string email)
    {
        var at = email.IndexOf('@');
        return at < 0 ? email : $"{email[..at]}-{this._suffix}{email[at..]}";
    }

    [Given("^系統有一名狀態為 \"(Active|Pending|Suspended)\" 的會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public Task Given會員(string status, string email, string password) =>
        MemberSeeder.SeedMemberAsync(testBase.Factory, this.A(email), Enum.Parse<MemberStatus>(status), password);

    [Given("^會員 \"([^\"]*)\" 的顯示名稱為 \"([^\"]*)\"$")]
    public Task Given顯示名稱(string email, string name) =>
        this.UpdateMemberAsync(this.A(email), member => member.DisplayName = name);

    [Given("^會員 \"([^\"]*)\" 已被停權$")]
    public Task Given停權(string email) =>
        this.UpdateMemberAsync(this.A(email), member => member.Status = MemberStatus.Suspended);

    [Given("^會員 \"([^\"]*)\" 已以密碼 \"([^\"]*)\" 登入並持有 Session Cookie$")]
    public async Task Given登入(string email, string password)
    {
        var actualEmail = this.A(email);
        using (var scope = testBase.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            var ldapOpts = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<IdentityApi.Directories.LdapOptions>>().CurrentValue;
            var member = await db.Members.SingleOrDefaultAsync(m => m.Email == actualEmail);
            if (member is not null && member.AuthSource == AuthSources.Ldap && !ldapOpts.IsConfigured)
            {
                var sessionStore = scope.ServiceProvider.GetRequiredService<SessionStore>();
                var sessionId = await sessionStore.CreateAsync(member.Id, SessionAuthMethods.Password, CancellationToken.None);
                var principal = MemberClaimsFactory.Build(member, Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
                var cookieOpts = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>()
                    .Get(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
                var ticket = new Microsoft.AspNetCore.Authentication.AuthenticationTicket(principal, Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
                this._cookieByEmail[email] = $"{cookieOpts.Cookie.Name}={cookieOpts.TicketDataFormat.Protect(ticket)}";
                return;
            }
        }

        using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(actualEmail, password, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var values));
        this._cookieByEmail[email] = string.Join("; ", values).Split(';')[0].Trim();
    }

    // ---- 顯示名稱 ----

    [When("^會員 \"([^\"]*)\" 將顯示名稱修改為 \"([^\"]*)\"$")]
    public Task When改名(string email, string name) =>
        this.PatchProfileAsync(this._cookieByEmail[email], null, new { displayName = name });

    [When("^會員 \"([^\"]*)\" 將顯示名稱修改為 (\\d+) 個字的名稱$")]
    public Task When改名長度(string email, int length) =>
        this.PatchProfileAsync(this._cookieByEmail[email], null, new { displayName = new string('名', length) });

    [When("^會員 \"([^\"]*)\" 同時將顯示名稱修改為 \"([^\"]*)\" 並將職稱修改為 \"([^\"]*)\"$")]
    public Task When同時修改(string email, string name, string jobTitle) =>
        this.PatchProfileAsync(this._cookieByEmail[email], null, new { displayName = name, jobTitle });

    [Then("^會員 \"([^\"]*)\" 的職稱應為空$")]
    public async Task Then職稱為空(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(candidate => candidate.Email == this.A(email));
        Assert.Null(member.JobTitle);
    }

    [When("^會員 \"([^\"]*)\" 只將職稱修改為 \"([^\"]*)\"$")]
    public Task When只改職稱(string email, string jobTitle) =>
        this.PatchProfileAsync(this._cookieByEmail[email], null, new { jobTitle });

    [When("^會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 將顯示名稱修改為 \"([^\"]*)\"$")]
    public async Task When以Bearer改名(string email, string scope, string name) =>
        await this.PatchProfileAsync(null, await this.BearerAsync(email, scope), new { displayName = name });

    [When("^會員 \"([^\"]*)\" 改以 Client \"([^\"]*)\"、含 \"([^\"]*)\" 範疇的 Bearer Token 將顯示名稱修改為 \"([^\"]*)\"$")]
    public async Task When以ClientBearer改名(string email, string clientId, string scope, string name) =>
        await this.PatchProfileAsync(null, await this.BearerAsync(email, scope, clientId), new { displayName = name });

    [When("^匿名使用者將顯示名稱修改為 \"([^\"]*)\"$")]
    public Task When匿名改名(string name) => this.PatchProfileAsync(null, null, new { displayName = name });

    [Then("^回應的顯示名稱應為 \"([^\"]*)\"$")]
    public void Then回應顯示名稱(string expected) =>
        Assert.Equal(expected, JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("displayName").GetString());

    [Then("^會員 \"([^\"]*)\" 讀取個人檔案的顯示名稱應為 \"([^\"]*)\"$")]
    public async Task Then讀取顯示名稱(string email, string expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._cookieByEmail[email]);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(expected, JsonDocument.Parse(body).RootElement.GetProperty("displayName").GetString());
    }

    // ---- Email 變更 ----

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 申請將 Email 變更為 \"([^\"]*)\"$")]
    public async Task Given申請變更(string email, string password, string newEmail)
    {
        await this.When申請變更(email, password, newEmail);
    }

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 申請將 Email 變更為 (\\d+) 個字元的 Email$")]
    public async Task When申請變更長度(string email, string password, int length)
    {
        // A() 會在 @ 前加 9 個字元（-後綴），本地部分預先扣掉，讓最終長度剛好是 length。
        var local = new string('a', length - "@example.com".Length - (this._suffix.Length + 1));
        await this.When申請變更(email, password, $"{local}@example.com");
    }

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 申請將 Email 變更為 \"([^\"]*)\"$")]
    public async Task When申請變更(string email, string password, string newEmail)
    {
        await this.RequestChangeAsync(this._cookieByEmail[email], null, password, newEmail);
        if (testBase.LastResponse?.StatusCode == HttpStatusCode.Accepted)
        {
            var token = await this.CaptureNewTokenAsync(this.A(newEmail));
            this._tokenByMember[email] = token;
        }
    }

    [Then("^回應應帶有 Retry-After 標頭$")]
    public void ThenRetryAfter() => Assert.True(testBase.LastResponse!.Headers.Contains("Retry-After"));

    [Then("^該信內容應原樣包含 \"([^\"]*)\"$")]
    public void Then信內容原樣(string text) => Assert.Contains(text, this._lastMailBody);

    [Then("^該信內容不應包含 \"([^\"]*)\"$")]
    public void Then信內容不含(string text) => Assert.DoesNotContain(text, this._lastMailBody);

    [Then("^會員 \"([^\"]*)\" 的 Email 驗證時間應為目前時間$")]
    public async Task Then驗證時間(string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._cookieByEmail[email]);
        using var response = await testBase.Client.SendAsync(request);
        var verifiedAt = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("emailVerifiedAt").GetDateTimeOffset();
        Assert.True((testBase.TimeProvider.GetUtcNow() - verifiedAt).Duration() < TimeSpan.FromSeconds(1));
    }

    [Given("^會員 \"([^\"]*)\" 將密碼改為 \"([^\"]*)\"$")]
    public async Task Given改密碼(string email, string newPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/password")
        {
            Content = JsonContent.Create(new { currentPassword = "P@ssw0rd2026!", newPassword, confirmPassword = newPassword }),
        };
        await this.SendAsync(request, this._cookieByEmail[email], null);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);

        // 改密碼會輪替安全戳記，目前這台改用回應重新發行的 Cookie。
        Assert.True(testBase.LastResponse.Headers.TryGetValues("Set-Cookie", out var values));
        this._cookieByEmail[email] = string.Join("; ", values).Split(';')[0].Trim();
    }

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 登出所有裝置$")]
    public async Task Given登出所有裝置(string email, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/sessions/logout-all")
        {
            Content = JsonContent.Create(new { currentPassword = password }),
        };
        await this.SendAsync(request, this._cookieByEmail[email], null);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Given("^會員 \"([^\"]*)\" 已申請忘記密碼並取得重設權杖$")]
    public async Task Given取得重設權杖(string email) => this._resetToken = await this.ForgotAsync(email);

    [Given("^會員 \"([^\"]*)\" 已透過忘記密碼流程將密碼重設為 \"([^\"]*)\"$")]
    public async Task Given重設密碼(string email, string newPassword)
    {
        var token = await this.ForgotAsync(email);
        await this.ResetAsync(token, newPassword);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);
    }

    [Then("^會員 \"([^\"]*)\" 的重設權杖使用該權杖重設密碼應回應 (\\d+)$")]
    public async Task Then重設權杖(string email, int status)
    {
        await this.ResetAsync(this._resetToken, "An0ther-P@ssw0rd2026!");
        Assert.Equal(status, (int)testBase.LastResponse!.StatusCode);
    }

    [When("^匿名使用者以密碼 \"([^\"]*)\" 申請將 Email 變更為 \"([^\"]*)\"$")]
    public Task When匿名申請(string password, string newEmail) => this.RequestChangeAsync(null, null, password, newEmail);

    [When("^會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 申請將 Email 變更為 \"([^\"]*)\"$")]
    public async Task When以Bearer申請(string email, string scope, string newEmail) =>
        await this.RequestChangeAsync(null, await this.BearerAsync(email, scope), "P@ssw0rd2026!", newEmail);

    [Given("^時間經過 (\\d+) 秒$")]
    [When("^時間經過 (\\d+) 秒$")]
    public void 時間經過秒(int seconds) => testBase.TimeProvider.Advance(TimeSpan.FromSeconds(seconds));

    [Given("^使用者以寄到 \"([^\"]*)\" 的確認信中的權杖確認 Email 變更$")]
    [When("^使用者以寄到 \"([^\"]*)\" 的確認信中的權杖確認 Email 變更$")]
    public Task When確認(string recipient) => this.ConfirmAsync(this._tokenByRecipient[this.A(recipient)]);

    [Given("^使用者以寄給會員 \"([^\"]*)\" 的權杖確認 Email 變更$")]
    [When("^使用者以寄給會員 \"([^\"]*)\" 的權杖確認 Email 變更$")]
    public Task When以會員權杖確認(string email) => this.ConfirmAsync(this._tokenByMember[email]);

    private int[] _concurrentStatuses = [];

    [When("^使用者同時以寄到 \"([^\"]*)\" 的權杖送出兩次 Email 變更確認$")]
    public async Task When同時確認(string recipient)
    {
        var token = this._tokenByRecipient[this.A(recipient)];
        this._concurrentStatuses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/confirm-email-change", new { verificationToken = token });
            return (int)response.StatusCode;
        })));
    }

    [Then("^兩次確認的狀態碼應為一個 200、一個 410$")]
    public void Then一成一敗() => Assert.Equal([200, 410], this._concurrentStatuses.Order());

    [When("^使用者再次使用同一個權杖確認 Email 變更$")]
    public Task When再次確認() => this.ConfirmAsync(this._lastToken);

    [When("^使用者以權杖 \"([^\"]*)\" 確認 Email 變更$")]
    public Task When以指定權杖確認(string token) => this.ConfirmAsync(token);

    [Given("^會員 \"([^\"]*)\" 有一個尚未使用的註冊驗證權杖 \"([^\"]*)\"$")]
    public async Task Given註冊驗證權杖(string email, string rawToken)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this.A(email));
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.EmailVerification,
            ExpiresAt = testBase.TimeProvider.GetUtcNow().AddHours(24),
            CreatedAt = testBase.TimeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync();
    }

    [Given("^\"([^\"]*)\" 應收到 (\\d+) 封主旨為 \"([^\"]*)\" 的信$")]
    [Then("^\"([^\"]*)\" 應收到 (\\d+) 封主旨為 \"([^\"]*)\" 的信$")]
    public async Task Then收到信(string recipient, int count, string subject)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var to = await this.ResolveAsync(recipient);
        var messages = await db.OutboxMessages.AsNoTracking().Where(message => message.ToEmail == to && message.Subject == subject).ToListAsync();
        Assert.Equal(count, messages.Count);
        this._lastMailBody = count == 1 ? messages.Single().Body : string.Empty;
    }

    [Then("^該信內容應包含 \"([^\"]*)\"$")]
    public void Then信內容(string text) => Assert.Contains(this.A(text), this._lastMailBody);

    [Then("^會員 \"([^\"]*)\" 目前的登入 Email 仍為 \"([^\"]*)\"$")]
    [Then("^會員 \"([^\"]*)\" 目前的登入 Email 應為 \"([^\"]*)\"$")]
    public async Task Then目前Email(string memberKey, string expected)
    {
        // 會員以「申請時使用的 Email」找；Email 變更後 DB 的 Email 已改，改以 Session Cookie 讀個人檔案。
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._cookieByEmail[memberKey]);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var email = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("email").GetString();
        Assert.Equal(this.A(expected), email);
    }

    [Then("^回應的 Email 應為 \"([^\"]*)\"$")]
    public void Then回應Email(string expected) =>
        Assert.Equal(this.A(expected), JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("email").GetString());

    [StepDefinition("^以 Email \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入應回應 (\\d+)$")]
    public async Task Then登入狀態(string email, string password, int status)
    {
        using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(await this.ResolveAsync(email), password, null));
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Then("^會員 \"([^\"]*)\" 的 Session Cookie 呼叫取得個人檔案 API 應回應 (\\d+)$")]
    public async Task Then以Cookie取得個人檔案(string email, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", this._cookieByEmail[email]);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Then("^會員 \"([^\"]*)\" 的狀態應仍為 \"([^\"]*)\"$")]
    public async Task Then狀態(string email, string status)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.AsNoTracking().SingleAsync(candidate => candidate.Email == this.A(email));
        Assert.Equal(Enum.Parse<MemberStatus>(status), member.Status);
    }

    [Then("^資料庫中不應有任何權杖欄位等於寄到 \"([^\"]*)\" 的信中的權杖$")]
    public async Task Then權杖不外洩(string recipient)
    {
        var raw = this._tokenByRecipient[this.A(recipient)];
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        Assert.False(await db.VerificationTokens.AnyAsync(token => token.TokenHash == raw));
        Assert.True(await db.VerificationTokens.AnyAsync(token => token.TokenHash == VerificationTokenHasher.Hash(raw)));
    }

    // ---- 手機 ----

    [Given("^已為手機 \"([^\"]*)\" 發送驗證碼$")]
    public async Task Given發送驗證碼(string phone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var otpService = scope.ServiceProvider.GetRequiredService<ISmsOtpService>();
        this._otpByPhone[phone] = (await otpService.GenerateOtpAsync(this.P(phone), SmsOtpPurpose.PhoneVerification)).Code;
    }

    [Given("^手機 \"([^\"]*)\" 的驗證碼已過期$")]
    public async Task Given驗證碼過期(string phone)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var target = this.P(phone);
        var otp = await db.SmsOtps.Where(candidate => candidate.PhoneNumber == target).OrderByDescending(candidate => candidate.CreatedAt).FirstAsync();
        otp.ExpiresAt = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await db.SaveChangesAsync();
    }

    [Given("^會員 \"([^\"]*)\" 已綁定手機 \"([^\"]*)\"$")]
    [Given("^會員 \"([^\"]*)\" 有已驗證的手機 \"([^\"]*)\"$")]
    public Task Given已綁定手機(string email, string phone) =>
        this.UpdateMemberAsync(this.A(email), member =>
        {
            member.PhoneNumber = this.P(phone);
            member.PhoneVerifiedAt = testBase.TimeProvider.GetUtcNow();
        });

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與手機 \"([^\"]*)\" 的驗證碼變更手機為 \"([^\"]*)\"$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與手機 \"([^\"]*)\" 的驗證碼變更手機為 \"([^\"]*)\"$")]
    public Task When變更手機(string email, string password, string codePhone, string newPhone) =>
        this.ChangePhoneAsync(this._cookieByEmail[email], null, password, this._otpByPhone[codePhone], this.P(newPhone));

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 變更手機為 \"([^\"]*)\"$")]
    public Task When以指定驗證碼變更手機(string email, string password, string code, string newPhone) =>
        this.ChangePhoneAsync(this._cookieByEmail[email], null, password, code, this.P(newPhone));

    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 變更手機為原樣的 \"([^\"]*)\"$")]
    public Task When以原樣手機變更(string email, string password, string code, string newPhone) =>
        this.ChangePhoneAsync(this._cookieByEmail[email], null, password, code, newPhone);

    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 與驗證碼 \"([^\"]*)\" 連續 (\\d+) 次變更手機為 \"([^\"]*)\"$")]
    public async Task Given連續變更(string email, string password, string code, int times, string newPhone)
    {
        for (var i = 0; i < times; i++)
        {
            await this.ChangePhoneAsync(this._cookieByEmail[email], null, password, code, this.P(newPhone));
            Assert.Equal(HttpStatusCode.BadRequest, testBase.LastResponse!.StatusCode);
        }
    }

    [When("^匿名使用者以密碼 \"([^\"]*)\" 與手機 \"([^\"]*)\" 的驗證碼變更手機為 \"([^\"]*)\"$")]
    public Task When匿名變更手機(string password, string codePhone, string newPhone) =>
        this.ChangePhoneAsync(null, null, password, this._otpByPhone[codePhone], this.P(newPhone));

    [When("^會員 \"([^\"]*)\" 改以含 \"([^\"]*)\" 範疇的 Bearer Token 以密碼 \"([^\"]*)\" 與手機 \"([^\"]*)\" 的驗證碼變更手機為 \"([^\"]*)\"$")]
    public async Task When以Bearer變更手機(string email, string scope, string password, string codePhone, string newPhone) =>
        await this.ChangePhoneAsync(null, await this.BearerAsync(email, scope), password, this._otpByPhone[codePhone], this.P(newPhone));

    [Then("^回應的手機應為 \"([^\"]*)\"$")]
    public void Then回應手機(string expected) =>
        Assert.Equal(this.P(expected), JsonDocument.Parse(this._lastRawBody).RootElement.GetProperty("phoneNumber").GetString());

    [Then("^會員 \"([^\"]*)\" 的手機應為 \"([^\"]*)\"$")]
    public async Task Then會員手機(string email, string expected) =>
        Assert.Equal(this.P(expected), (await this.MemberAsync(email)).PhoneNumber);

    [Then("^會員 \"([^\"]*)\" 的手機應為空$")]
    public async Task Then會員手機為空(string email) => Assert.Null((await this.MemberAsync(email)).PhoneNumber);

    [Then("^會員 \"([^\"]*)\" 的手機驗證時間應為目前時間$")]
    public async Task Then手機驗證時間(string email)
    {
        var verifiedAt = (await this.MemberAsync(email)).PhoneVerifiedAt;
        Assert.NotNull(verifiedAt);
        Assert.True((testBase.TimeProvider.GetUtcNow() - verifiedAt.Value).Duration() < TimeSpan.FromSeconds(1));
    }

    [Then("^以手機 \"([^\"]*)\" 與密碼 \"([^\"]*)\" 登入應回應 (\\d+)$")]
    public async Task Then以手機登入(string phone, string password, int status)
    {
        using var response = await testBase.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(this.P(phone), password, null));
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Then("^該信內容應包含手機 \"([^\"]*)\" 的遮罩$")]
    public void Then信含遮罩(string phone)
    {
        var full = this.P(phone);
        Assert.Contains(new string('*', full.Length - 3) + full[^3..], this._lastMailBody);
    }

    [Given("^會員 \"([^\"]*)\" 填寫過但未驗證的手機 \"([^\"]*)\"$")]
    public Task Given未驗證手機(string email, string phone) =>
        this.UpdateMemberAsync(this.A(email), member =>
        {
            member.PhoneNumber = this.P(phone);
            member.PhoneVerifiedAt = null;
        });

    [Given("^已為手機 \"([^\"]*)\" 發送用途為 \"([^\"]*)\" 的驗證碼$")]
    public async Task Given發送指定用途驗證碼(string phone, string purpose)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var otpService = scope.ServiceProvider.GetRequiredService<ISmsOtpService>();
        this._otpByPhone[phone] = (await otpService.GenerateOtpAsync(this.P(phone), Enum.Parse<SmsOtpPurpose>(purpose))).Code;
    }

    [Then("^該信內容不應包含完整手機 \"([^\"]*)\"$")]
    public void Then信不含完整手機(string phone) => Assert.DoesNotContain(this.P(phone), this._lastMailBody);

    // ---- 內部 ----

    private async Task ChangePhoneAsync(string? cookie, string? bearer, string password, string code, string phoneNumber)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/member/phone")
        {
            Content = JsonContent.Create(new { phoneNumber, code, currentPassword = password }),
        };
        await this.SendAsync(request, cookie, bearer);
    }

    private async Task<Member> MemberAsync(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        return await db.Members.AsNoTracking().SingleAsync(candidate => candidate.Email == this.A(email));
    }


    private async Task<string> CaptureNewTokenAsync(string recipient)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var messages = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == recipient && message.Subject == ConfirmationSubject)
            .ToListAsync();
        var fresh = messages.First(message => !this._seenMailIds.Contains(message.Id));
        this._seenMailIds.Add(fresh.Id);
        var token = System.Text.RegularExpressions.Regex.Match(fresh.Body, "token=([0-9A-Fa-f]+)").Groups[1].Value;
        Assert.NotEmpty(token);
        this._tokenByRecipient[recipient] = token;
        return token;
    }

    private async Task<string> ForgotAsync(string email)
    {
        var to = this.A(email);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/forgot-password")
        {
            Content = JsonContent.Create(new { email = to }),
        };
        await this.SendAsync(request, null, null);
        Assert.Equal(HttpStatusCode.OK, testBase.LastResponse!.StatusCode);

        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var mail = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.ToEmail == to && message.Subject == "重設您的密碼")
            .OrderByDescending(message => message.CreatedAt)
            .FirstAsync();
        return System.Text.RegularExpressions.Regex.Match(mail.Body, "token=([0-9A-Fa-f]+)").Groups[1].Value;
    }

    private async Task ResetAsync(string token, string newPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/reset-password")
        {
            Content = JsonContent.Create(new { verificationToken = token, newPassword, confirmPassword = newPassword }),
        };
        await this.SendAsync(request, null, null);
    }

    private async Task RequestChangeAsync(string? cookie, string? bearer, string password, string newEmail)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change")
        {
            Content = JsonContent.Create(new { newEmail = this.A(newEmail), currentPassword = password }),
        };
        await this.SendAsync(request, cookie, bearer);
    }

    private async Task ConfirmAsync(string token)
    {
        this._lastToken = token;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/confirm-email-change")
        {
            Content = JsonContent.Create(new { verificationToken = token }),
        };
        await this.SendAsync(request, null, null);
    }

    private async Task PatchProfileAsync(string? cookie, string? bearer, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/member/profile") { Content = JsonContent.Create(body) };
        await this.SendAsync(request, cookie, bearer);
    }

    private async Task SendAsync(HttpRequestMessage request, string? cookie, string? bearer)
    {
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        var response = await testBase.SendAndRecordAsync(request);
        this._lastRawBody = await response.Content.ReadAsStringAsync();
    }

    private async Task<string> BearerAsync(string email, string scope, string? clientId = null)
    {
        using var scopeProvider = testBase.Factory.Services.CreateScope();
        var db = scopeProvider.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var memberId = (await db.Members.AsNoTracking().SingleAsync(member => member.Email == this.A(email))).Id;
        return TestJwtIssuer.Create(memberId, scope, clientId: clientId);
    }

    private async Task UpdateMemberAsync(string email, Action<Member> change)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == email);
        change(member);
        await db.SaveChangesAsync();
    }
}
