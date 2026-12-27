using IdentityApi.Security;
using System.Security.Claims;
using IdentityApi.OAuth;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.OAuth.Controllers;

public class AuthorizationController(
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    ConsentTicketService tickets,
    FieldConsentService fieldConsents,
    TimeProvider timeProvider,
    IConfiguration configuration,
    PasswordExpiryGuard expiryGuard,
    TwoFactorGuard twoFactorGuard) : Controller
{
    [HttpGet("~/connect/authorize")]
    public async Task<IActionResult> Authorize()
    {
        var request = this.HttpContext.GetOpenIddictServerRequest()
                      ?? throw new InvalidOperationException("無法取得 OpenID Connect 請求。");

        var session = await this.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (!session.Succeeded)
        {
            // OIDC：prompt=none 不得出現登入畫面，須以 login_required 回報（Silent SSO 靜默續期用）。
            if (request.HasPromptValue(PromptValues.None))
            {
                return this.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.LoginRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "會員尚未登入。",
                    }),
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            var loginUrl = configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login";

            var returnUrl = PublicUrl.Absolute(this.Request, configuration, this.Request.Path + this.Request.QueryString.Value);
            return this.Redirect(QueryHelpers.AddQueryString(loginUrl, "returnUrl", returnUrl));
        }

        // #113：密碼到期時不發新的授權（社群登入的 Session 不受影響）。
        if (await expiryGuard.IsRestrictedAsync(session.Principal!, this.HttpContext.RequestAborted))
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return this.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InteractionRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = PasswordExpiryGuard.ErrorTitle,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorUri] = PasswordExpiryGuard.ErrorType,
                    }),
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            return this.Redirect(expiryGuard.PageUrl(PublicUrl.Absolute(this.Request, configuration, this.Request.Path + this.Request.QueryString.Value)));
        }

        // #123：超級管理員啟用二階段驗證前不發授權（密碼到期優先）。
        if (await twoFactorGuard.IsRestrictedAsync(session.Principal!, this.HttpContext.RequestAborted))
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return this.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InteractionRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = TwoFactorGuard.ErrorTitle,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorUri] = TwoFactorGuard.ErrorType,
                    }),
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            return this.Redirect(twoFactorGuard.PageUrl());
        }

        var application = await applications.FindByClientIdAsync(request.ClientId!)
                          ?? throw new InvalidOperationException("Client 應已由 OpenIddict 驗證存在。");

        var memberId = session.Principal!.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var applicationId = (await applications.GetIdAsync(application))!;
        string authorizationId;

        if (await applications.GetConsentTypeAsync(application) == ConsentTypes.Implicit)
        {
            // 第一方免同意也要建立授權紀錄，Refresh Token 才能掛在其下，重複使用時才撤銷得了整個授權。
            // ponytail: Ad-hoc 授權紀錄不會自動清除，量大時加入 OpenIddict.Quartz 的 Prune 排程。
            authorizationId = await authorizations.CreateForMemberAsync(
                applicationId, memberId, AuthorizationTypes.AdHoc, request.GetScopes(), timeProvider.GetUtcNow());
        }
        else
        {
            // 第三方 Client：找得到會員先前同意過（涵蓋本次範疇）且無需重新同意欄位變更的授權紀錄才免詢問，否則進入 Consent 流程。
            var existing = await authorizations.FindAsync(
                memberId, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, [.. request.GetScopes()])
                .FirstOrDefaultAsync();
            var existingId = existing is null ? null : await authorizations.GetIdAsync(existing);
            var approvedFields = await fieldConsents.GetApprovedAppFieldsAsync(request.ClientId!, this.HttpContext.RequestAborted);
            if (existingId is null
                || await fieldConsents.NeedsReconsentAsync(
                    existingId,
                    approvedFields,
                    this.HttpContext.RequestAborted))
            {
                // OIDC：prompt=none 不得出現同意畫面，須以 consent_required 回報。
                if (request.HasPromptValue(PromptValues.None))
                {
                    return this.Forbid(
                        new AuthenticationProperties(new Dictionary<string, string?>
                        {
                            [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.ConsentRequired,
                            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "此應用程式需要會員授權同意。",
                        }),
                        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                }

                var consentId = tickets.Issue(
                    Guid.Parse(memberId), request.ClientId!, request.RedirectUri!, request.State, [.. request.GetScopes()],
                    this.Request.QueryString.Value ?? string.Empty,
                    [.. approvedFields]);
                var consentUrl = configuration["Auth:MemberConsentUrl"] ?? "https://member.1111.com.tw/oauth/consent";
                return this.Redirect(QueryHelpers.AddQueryString(consentUrl, "consent_id", consentId));
            }

            authorizationId = existingId;
        }

        var identity = new ClaimsIdentity(
            TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, memberId);
        identity.SetClaim(MemberSnapshot.SecurityStampClaim, session.Principal.FindFirstValue(MemberSnapshot.SecurityStampClaim));

        // Token 綁定登入 Session（ADR-0012、0018）：沿用 Cookie 內的 Session 識別碼。
        identity.SetClaim(SessionClaims.TokenSessionClaim, session.Principal.FindFirstValue(SessionClaims.SessionIdClaim));

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(request.GetScopes());
        principal.SetAuthorizationId(authorizationId);
        // Security Stamp 不放任何 JWT，只留在 Authorization Code / Refresh Token 內，換票時用來比對會員密碼是否已變更。
        principal.SetDestinations(claim => claim.Type switch
        {
            MemberSnapshot.SecurityStampClaim => [],
            SessionClaims.TokenSessionClaim => [Destinations.AccessToken],
            _ => [Destinations.AccessToken, Destinations.IdentityToken],
        });

        return this.SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
