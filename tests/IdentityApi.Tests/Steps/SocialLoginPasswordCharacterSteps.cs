using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #121：特殊符號只認 ASCII 標點。併入 SocialLoginSteps 是為了沿用社群登入與設定密碼的流程。
public partial class SocialLoginSteps
{
    private const string SeedPassword = "Original@Passw0rd1";

    private string _subjectEmail = string.Empty;
    private string? _newPasswordTicket; // 重設權杖、變更票證或設定密碼驗證碼；改送時沿用同一張。
    private (string? Hash, DateTimeOffset? ChangedAt) _passwordSnapshot;
    private readonly List<(char Character, int Status)> _registrations = [];

    [Given("^一個可於「(註冊|變更密碼|重設密碼|到期強制變更|設定密碼)」送出新密碼的使用者$")]
    public async Task Given可送出新密碼的使用者(string entry)
    {
        this._subjectEmail = $"pw-chars-{Guid.NewGuid():N}@1111.test";
        switch (entry)
        {
            case "註冊":
                return;
            case "變更密碼":
                await this.SeedSubjectAsync(SeedPassword);
                await this.LoginSubjectAsync(SeedPassword);
                break;
            case "重設密碼":
                await this.SeedSubjectAsync(SeedPassword);
                this._newPasswordTicket = await this.IssueResetTokenAsync();
                break;
            case "到期強制變更":
                await this.SeedSubjectAsync(SeedPassword);
                await this.BackdatePasswordAsync(181);
                await testBase.SendAndRecordAsync(Json(HttpMethod.Post, "/api/v1/auth/login", new { email = this._subjectEmail, password = SeedPassword }));
                this._newPasswordTicket = await ReadChangeTokenAsync();
                break;
            case "設定密碼":
                this.SetUser(this._subjectEmail, this._subjectEmail, "設密碼會員");
                await this.LoginAsync(this.NewBrowser(), "google", null);
                this.Given記下Session("甲");
                await this.Given已寄送("甲");
                this._newPasswordTicket = await this.LatestSetPasswordCodeAsync(this._subjectEmail);
                break;
        }

        var member = await this.FindMemberAsync(this._subjectEmail);
        this._passwordSnapshot = (member.PasswordHash, member.PasswordChangedAt);
    }

    [When("^於「(.+)」(?:送出|改送)新密碼 \"([^\"]*)\"$")]
    public async Task When送出新密碼(string entry, string password)
    {
        switch (entry)
        {
            case "註冊":
                await this.RegisterAsync(this._subjectEmail, password);
                break;
            case "變更密碼":
                await this.ChangeSubjectPasswordAsync(SeedPassword, password);
                break;
            case "重設密碼":
                await testBase.SendAndRecordAsync(Json(HttpMethod.Post, "/api/v1/auth/reset-password", new { verificationToken = this._newPasswordTicket, newPassword = password, confirmPassword = password }));
                break;
            case "到期強制變更":
                await this.ChangeExpiredPasswordAsync(this._newPasswordTicket!, password);
                break;
            case "設定密碼":
                await this.SetPasswordAsync("甲", this._newPasswordTicket!, password, password);
                break;
            default:
                throw new InvalidOperationException($"未定義的入口：{entry}");
        }
    }

    [Then("^「(.+)」不應有任何密碼被建立或變更$")]
    public async Task Then密碼沒有變更(string entry)
    {
        if (entry == "註冊")
        {
            using var scope = testBase.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
            Assert.False(await db.Members.AnyAsync(candidate => candidate.Email == this._subjectEmail));
            return;
        }

        var member = await this.FindMemberAsync(this._subjectEmail);
        Assert.Equal(this._passwordSnapshot, (member.PasswordHash, member.PasswordChangedAt));
    }

    [Then("^「(.+)」應成功$")]
    public void Then入口成功(string entry) =>
        Assert.Equal(entry switch { "註冊" => 201, "設定密碼" => 204, _ => 200 }, (int)testBase.LastResponse!.StatusCode);

    [Then("^可用新密碼 \"([^\"]*)\" 通過密碼驗證$")]
    public async Task Then新密碼通過驗證(string password)
    {
        var member = await this.FindMemberAsync(this._subjectEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Member>>();
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(member, member.PasswordHash!, password));
    }

    [When("^逐一以 \"([^\"]*)\" 加上下列每一個字元作為密碼註冊不同帳號$")]
    public async Task When逐字元註冊(string prefix, string characters)
    {
        foreach (var (character, index) in characters.Select((character, index) => (character, index)))
        {
            // 超過註冊限流配額，每次換一個客戶端 IP（測試連線來自受信任代理）。
            await this.RegisterAsync($"pw-ascii-{Guid.NewGuid():N}@1111.test", prefix + character, $"10.121.0.{index + 1}");
            this._registrations.Add((character, (int)testBase.LastResponse!.StatusCode));
        }
    }

    [Then("^共 (\\d+) 次註冊應全部回應 (\\d+)$")]
    public void Then全部註冊結果(int count, int status)
    {
        Assert.Equal(count, this._registrations.Count);
        var failed = this._registrations.Where(result => result.Status != status).ToList();
        Assert.True(failed.Count == 0, "未如預期的字元：" + string.Join(" ", failed.Select(result => $"{result.Character}={result.Status}")));
    }

    [Given("^一名既有會員 \"([^\"]*)\"，密碼為 \"([^\"]*)\"$")]
    public async Task Given既有會員(string email, string password)
    {
        this._subjectEmail = email;
        await this.SeedSubjectAsync(password);
    }

    [Given("^該既有會員已以密碼 \"([^\"]*)\" 登入$")]
    public Task Given既有會員登入(string password) => this.LoginSubjectAsync(password);

    [Given("^該既有會員的密碼已於 (\\d+) 天前設定$")]
    public Task Given既有會員密碼設定時間(int days) => this.BackdatePasswordAsync(days);

    [When("^該既有會員將密碼由 \"([^\"]*)\" 改為 \"([^\"]*)\"$")]
    public Task When既有會員改密碼(string current, string next) => this.ChangeSubjectPasswordAsync(current, next);

    [When("^該既有會員以變更票證設定新密碼 \"([^\"]*)\"$")]
    public async Task When既有會員以票證改密碼(string password) =>
        await this.ChangeExpiredPasswordAsync(await ReadChangeTokenAsync(), password);

    private static HttpRequestMessage Json(HttpMethod method, string url, object body) => new(method, url) { Content = JsonContent.Create(body) };

    private Task SeedSubjectAsync(string password) =>
        MemberSeeder.SeedMemberAsync(testBase.Factory, this._subjectEmail, MemberStatus.Active, password);

    private async Task LoginSubjectAsync(string password)
    {
        var response = await testBase.SendAndRecordAsync(Json(HttpMethod.Post, "/api/v1/auth/login", new { email = this._subjectEmail, password }));
        Assert.Equal(200, (int)response.StatusCode);
        this._sessions["既有"] = SessionCookieOf(response)!;
    }

    private Task ChangeSubjectPasswordAsync(string current, string next) =>
        this.SessionSendAsync("既有", HttpMethod.Put, "/api/v1/member/password", JsonSerializer.Serialize(new { currentPassword = current, newPassword = next, confirmPassword = next }));

    private Task ChangeExpiredPasswordAsync(string changeToken, string password) =>
        testBase.SendAndRecordAsync(Json(HttpMethod.Post, "/api/v1/auth/expired-password", new { changeToken, newPassword = password, confirmPassword = password }));

    private async Task<string> ReadChangeTokenAsync() =>
        JsonDocument.Parse(await testBase.LastResponse!.Content.ReadAsStringAsync()).RootElement.GetProperty("changeToken").GetString()!;

    private async Task RegisterAsync(string email, string password, string? ip = null)
    {
        var token = await this.IssueRegistrationTokenAsync(email);
        var request = Json(HttpMethod.Post, "/api/v1/auth/register/complete", new
        {
            verificationToken = token,
            password,
            confirmPassword = password,
            displayName = "王大明",
        });
        if (ip is not null)
        {
            request.Headers.Add("X-Forwarded-For", ip);
        }

        await testBase.SendAndRecordAsync(request);
    }

    private async Task<string> IssueRegistrationTokenAsync(string email)
    {
        var rawToken = VerificationTokenGenerator.Generate();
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
        return rawToken;
    }

    private async Task BackdatePasswordAsync(int days)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var member = await db.Members.SingleAsync(candidate => candidate.Email == this._subjectEmail);
        member.PasswordChangedAt = testBase.TimeProvider.GetUtcNow().AddDays(-days);
        await db.SaveChangesAsync();
    }

    private async Task<string> IssueResetTokenAsync()
    {
        var token = VerificationTokenGenerator.Generate();
        var member = await this.FindMemberAsync(this._subjectEmail);
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = testBase.TimeProvider.GetUtcNow();
        db.VerificationTokens.Add(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(token),
            Purpose = VerificationTokenPurpose.PasswordReset,
            ExpiresAt = now.AddMinutes(30),
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
        return token;
    }
}
