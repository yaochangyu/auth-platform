using System.Net;
using System.Net.Http.Json;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// 變更 Email 的第二因子步驟（#78）。
public partial class IdentityEditSteps
{
    [Given("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 並以 \"(目前的驗證碼|第 1 組復原碼|最近寄到的 Email 驗證碼|錯誤的驗證碼 000000|錯誤的 Email 驗證碼 000000|另一位會員的第 1 組復原碼|不帶第二因子)\" 申請將 Email 變更為 \"([^\"]*)\"$")]
    [When("^會員 \"([^\"]*)\" 以密碼 \"([^\"]*)\" 並以 \"(目前的驗證碼|第 1 組復原碼|最近寄到的 Email 驗證碼|錯誤的驗證碼 000000|錯誤的 Email 驗證碼 000000|另一位會員的第 1 組復原碼|不帶第二因子)\" 申請將 Email 變更為 \"([^\"]*)\"$")]
    public async Task When以第二因子申請變更(string email, string password, string factor, string newEmail)
    {
        object body = factor switch
        {
            "目前的驗證碼" => new { newEmail = this.A(newEmail), currentPassword = password, code = this.CodeNow(email) },
            "第 1 組復原碼" => new { newEmail = this.A(newEmail), currentPassword = password, recoveryCode = this._recoveryByEmail[email][0] },
            "最近寄到的 Email 驗證碼" => new { newEmail = this.A(newEmail), currentPassword = password, emailCode = await this.RecentEmailCodeAsync(email) },
            "錯誤的 Email 驗證碼 000000" => new { newEmail = this.A(newEmail), currentPassword = password, emailCode = "000000" },
            "另一位會員的第 1 組復原碼" => new { newEmail = this.A(newEmail), currentPassword = password, recoveryCode = this._recoveryByEmail["tfa-other@example.com"][0] },
            "錯誤的驗證碼 000000" => new { newEmail = this.A(newEmail), currentPassword = password, code = "000000" },
            _ => new { newEmail = this.A(newEmail), currentPassword = password },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/member/email-change") { Content = JsonContent.Create(body) };
        await this.SendAsync(request, this._cookieByEmail[email], null);
        if (testBase.LastResponse?.StatusCode == HttpStatusCode.Accepted)
        {
            this._tokenByMember[email] = await this.CaptureNewTokenAsync(this.A(newEmail));
        }
    }

    [Given("^會員 \"([^\"]*)\" 連續 (\\d+) 次以錯誤的驗證碼申請變更 Email$")]
    public async Task Given連續錯誤變更(string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await this.When以第二因子申請變更(email, "P@ssw0rd2026!", "錯誤的驗證碼 000000", "never-sent@example.com");
        }
    }

    [Then("^資料庫中會員 \"([^\"]*)\" 應有 (\\d+) 筆 Email 驗證碼$")]
    public async Task Then有Email驗證碼筆數(string email, int count)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var to = this.A(email);
        var memberId = await db.Members.AsNoTracking().Where(member => member.Email == to).Select(member => member.Id).SingleAsync();
        Assert.Equal(count, await db.EmailOtps.AsNoTracking().CountAsync(otp => otp.MemberId == memberId));
    }

    [Then("^會員 \"([^\"]*)\" 仍可使用 Email 驗證碼作為第二因子$")]
    public async Task Then仍綁定Email驗證碼(string email)
    {
        using var scope = testBase.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var to = this.A(email);
        var memberId = await db.Members.AsNoTracking().Where(member => member.Email == to).Select(member => member.Id).SingleAsync();
        Assert.True(await db.EmailOtpFactors.AsNoTracking().AnyAsync(factor => factor.MemberId == memberId));
    }
}
