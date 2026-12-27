using AuthShared;
using IdentityApi.OAuth;
using IdentityApi.Security;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.OAuth.Controllers;

public class TokenController(
    IMemberDirectory members,
    SessionStore sessions,
    TwoFactorGuard twoFactorGuard,
    FieldConsentService fieldConsents) : Controller
{
    // Code / Refresh Token 的驗證（PKCE、Client 認證、單次使用、輪替與重複使用偵測）皆由 OpenIddict 在到達此處前完成，
    // 這裡只需把已驗證票據內的身分原樣簽發成新的 Token。
    [HttpPost("~/connect/token")]
    [Produces("application/json")]
    public async Task<IActionResult> Exchange()
    {
        var request = this.HttpContext.GetOpenIddictServerRequest()
                      ?? throw new InvalidOperationException("無法取得 OpenID Connect 請求。");

        if (request.IsClientCredentialsGrantType())
        {
            return this.ExchangeClientCredentials(request);
        }

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            throw new InvalidOperationException("不支援的 grant_type。");
        }

        var result = await this.HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal!;

        // 會員改密碼/重設後 Security Stamp 已變更（ADR 0002），先前核發的 Code 與 Refresh Token 一律失效。
        // 一次查詢同時取得 Security Stamp 與 Role；會員不存在（member 為 null）同樣視為登入狀態已變更。
        var member = Guid.TryParse(principal.GetClaim(Claims.Subject), out var memberId)
            ? await members.GetAsync(memberId, this.HttpContext.RequestAborted)
            : null;
        if (member is null || principal.GetClaim(MemberSnapshot.SecurityStampClaim) != member.SecurityStamp)
        {
            return this.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "會員的登入狀態已變更，請重新授權。",
                }),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        // Token 綁定的 Session 已撤銷或過期（含建立滿 30 天的絕對上限）即失效；升版前沒有 sid 的 Token 一律拒絕（ADR 0018）。
        // 換票視為 Session 活動（節流與 Cookie 相同），否則只用第三方 App 的會員 14 天就被登出。
        if (!Guid.TryParse(principal.GetClaim(SessionClaims.TokenSessionClaim), out var sessionId)
            || await sessions.CheckAsync(sessionId, memberId, this.HttpContext.RequestAborted) == SessionCheck.Invalid)
        {
            return this.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "登入的裝置已被登出，請重新授權。",
                }),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        // #123：超級管理員沒有第二因子時不發管理 Token（授權碼與 Refresh Token 共用）。
        if (principal.HasScope(AuthScopes.AdminApi) && await twoFactorGuard.IsRestrictedAsync(memberId, this.HttpContext.RequestAborted))
        {
            return this.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = TwoFactorGuard.ErrorTitle,
                }),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        // 續約時重設 destination，確保新的 Access Token 仍帶 sid。
        principal.Claims.First(claim => claim.Type == SessionClaims.TokenSessionClaim).SetDestinations(Destinations.AccessToken);

        // #125 §5.9：ID Token 帶 account_type（隨 openid）與 email_verified（隨 openid + email）。
        // #202：第三方應用程式需套用欄位授權過濾；先移除既有的 email / email_verified，避免 Refresh Token 續約殘留。
        principal.RemoveClaims(Claims.Email);
        principal.RemoveClaims(Claims.EmailVerified);

        if (principal.HasScope(Scopes.OpenId))
        {
            principal.SetClaim("account_type", member.AccountType);
            principal.Claims.First(claim => claim.Type == "account_type").SetDestinations(Destinations.IdentityToken);

            if (principal.HasScope(Scopes.Email))
            {
                var ct = this.HttpContext.RequestAborted;
                var canIncludeEmail = await fieldConsents.IsImplicitClientAsync(request.ClientId, ct)
                    || await fieldConsents.CanReadFieldAsync(request.ClientId, principal.GetAuthorizationId(), MemberConsentFields.Email, ct);
                if (canIncludeEmail)
                {
                    if (!string.IsNullOrWhiteSpace(member.Email))
                    {
                        principal.SetClaim(Claims.Email, member.Email);
                        principal.Claims.First(claim => claim.Type == Claims.Email).SetDestinations(Destinations.IdentityToken);
                    }

                    principal.SetClaim(Claims.EmailVerified, !string.IsNullOrWhiteSpace(member.Email) && member.EmailVerified);
                    principal.Claims.First(claim => claim.Type == Claims.EmailVerified).SetDestinations(Destinations.IdentityToken);
                }
            }
        }

        // 管理後台的 Token 附上會員「當下」的平台角色（不沿用授權當時的值，降級的管理員換票時立即失去 admin）。
        // 未授予 admin_api 範疇的 Token 一律不帶角色，第三方看不到會員是否為管理員。
        if (principal.HasScope(AuthScopes.AdminApi))
        {
            principal.SetClaim(Claims.Role, member.Role);
            principal.Claims.First(claim => claim.Type == Claims.Role).SetDestinations(Destinations.AccessToken);
        }

        return this.SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Server-to-Server：沒有會員參與，Token 的身分是 Client 本身（sub = client_id）。
    // Client 認證與範疇權限已由 OpenIddict 驗證；不核發 Refresh Token 與 ID Token。
    private IActionResult ExchangeClientCredentials(OpenIddictRequest request)
    {
        // openid、offline_access 是會員身分與長期授權相關的範疇，對沒有會員的 M2M 沒有意義。
        if (request.GetScopes().Any(scope => scope is Scopes.OpenId or Scopes.OfflineAccess))
        {
            return this.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidScope,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "Client Credentials 不可要求 openid 或 offline_access 範疇。",
                }),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, request.ClientId);

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(request.GetScopes());
        principal.SetDestinations(_ => [Destinations.AccessToken]);

        return this.SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
