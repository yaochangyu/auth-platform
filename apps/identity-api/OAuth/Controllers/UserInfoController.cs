using System.Security.Claims;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.OAuth.Controllers;

public class UserInfoController(
    IMemberDirectory members,
    ISessionDirectory sessions,
    IOpenIddictApplicationManager applications,
    FieldConsentService fieldConsents,
    IdentityApiDbContext db) : Controller
{
    // Access Token 的簽章、過期與 Bearer 標頭解析由 OpenIddict Validation 處理，失敗時回 401 與 WWW-Authenticate。
    [Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]
    [HttpGet("~/connect/userinfo")]
    [HttpPost("~/connect/userinfo")]
    [Produces("application/json")]
    public async Task<IActionResult> UserInfo()
    {
        // OIDC Core 5.3.1：UserInfo 端點需要 openid 範疇。
        if (!this.User.HasScope(Scopes.OpenId))
        {
            return this.Forbid(
                Properties(Errors.InsufficientScope, "Access Token 未包含 openid 範疇。"),
                OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        }

        if (!Guid.TryParse(this.User.GetClaim(Claims.Subject), out var memberId)
            || await members.GetAsync(memberId, this.HttpContext.RequestAborted) is not { } member)
        {
            return this.Challenge(
                Properties(Errors.InvalidToken, "Access Token 對應的會員不存在。"),
                OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        }

        // 綁定的 Session 失效即拒絕（ADR 0018）；查詢 UserInfo 不算活動。沒有 sid 的升版前 Access Token 放行到到期。
        if (this.User.GetClaim(SessionClaims.TokenSessionClaim) is { } sid
            && (!Guid.TryParse(sid, out var sessionId) || !await sessions.IsActiveAsync(sessionId, memberId, this.HttpContext.RequestAborted)))
        {
            return this.Challenge(
                Properties(Errors.InvalidToken, "登入的裝置已被登出。"),
                OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        }

        // 第三方（非 Implicit）應用程式套用細粒度欄位授權過濾。
        var clientId = this.User.FindFirstValue(Claims.ClientId);
        if (!string.IsNullOrEmpty(clientId))
        {
            var application = await applications.FindByClientIdAsync(clientId, this.HttpContext.RequestAborted);
            if (application is not null && await applications.GetConsentTypeAsync(application, this.HttpContext.RequestAborted) != ConsentTypes.Implicit)
            {
                var fullMember = await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == memberId, this.HttpContext.RequestAborted);
                if (fullMember is not null)
                {
                    var filtered = await fieldConsents.GetFilteredDataAsync(
                        fullMember,
                        clientId,
                        this.User.GetAuthorizationId(),
                        forUserInfo: true,
                        this.HttpContext.RequestAborted);
                    if (filtered is not null)
                    {
                        this.Response.Headers.CacheControl = "no-store";
                        return this.Ok(filtered);
                    }
                }
            }
        }

        // 最小權限：只回傳 Access Token 內已授權範疇對應的欄位（account_type 隨 openid 提供）。
        var claims = new Dictionary<string, object>
        {
            [Claims.Subject] = memberId.ToString(),
        };

        if (this.User.HasScope(Scopes.OpenId))
        {
            claims["account_type"] = member.AccountType;
        }

        if (this.User.HasScope(Scopes.Email))
        {
            claims[Claims.Email] = member.Email;
            claims[Claims.EmailVerified] = member.EmailVerified;
        }

        if (this.User.HasScope(Scopes.Profile))
        {
            claims[Claims.Nickname] = member.DisplayName;
            claims[Claims.UpdatedAt] = member.UpdatedAt.ToUnixTimeSeconds();
        }

        this.Response.Headers.CacheControl = "no-store";
        return this.Ok(claims);
    }

    private static AuthenticationProperties Properties(string error, string description) =>
        new(new Dictionary<string, string?>
        {
            [OpenIddictValidationAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictValidationAspNetCoreConstants.Properties.ErrorDescription] = description,
        });
}
