using System.Security.Claims;
using IdentityApi.Handlers;
using IdentityApi.Security;
using IdentityApi.Social;
using IdentityApi.Validators;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Client.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Controllers;

public record SocialProviderListResponse(IReadOnlyList<string> Providers);

[ApiController]
[AllowAnonymous]
[Route("api/v1/auth/external")]
public class ExternalAuthController(
    SocialProviderCatalog catalog,
    SocialLoginHandler socialLoginHandler,
    SessionStore sessionStore,
    LoginAttemptRecorder loginAttemptRecorder,
    IConfiguration configuration) : IdentityApiControllerBase
{
    private const string ReturnUrlItem = "returnUrl";

    [HttpGet("providers")]
    [ProducesResponseType(typeof(SocialProviderListResponse), StatusCodes.Status200OK)]
    public IActionResult ListProviders() => this.Ok(new SocialProviderListResponse([.. catalog.Providers.Select(provider => provider.Name)]));

    [HttpGet("{provider}/login")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult Login(string provider, [FromQuery] string? returnUrl)
    {
        if (catalog.Find(provider) is null)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/social-provider-not-found",
                title: "社群登入提供者不存在或未啟用",
                statusCode: StatusCodes.Status404NotFound);
        }

        if (!ReturnUrlPolicy.IsValid(returnUrl, !configuration.GetValue("Auth:RequireHttps", true), allowRelative: false))
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-return-url",
                title: "returnUrl 須為 .1111.com.tw 網域下的絕對網址",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var properties = new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictClientAspNetCoreConstants.Properties.ProviderName] = provider,
            [ReturnUrlItem] = returnUrl,
        });
        return this.Challenge(properties, OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
    }

    [HttpGet("{provider}/callback")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> Callback(string provider, CancellationToken cancellationToken)
    {
        var result = await this.HttpContext.AuthenticateAsync(OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal;
        var subject = principal?.FindFirstValue(Claims.Subject);
        if (!result.Succeeded || principal is null || string.IsNullOrEmpty(subject)
            || principal.FindFirstValue(Claims.Private.ProviderName) != provider)
        {
            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var profile = new SocialProfile(
            provider,
            subject,
            principal.FindFirstValue(Claims.Email),
            bool.TryParse(principal.FindFirstValue(Claims.EmailVerified), out var verified) && verified,
            principal.FindFirstValue(Claims.Name));

        var outcome = await socialLoginHandler.HandleAsync(profile, cancellationToken);
        switch (outcome.Outcome)
        {
            case SocialLoginOutcome.LinkRequired:
                return this.LoginPageRedirect(("social", "link-required"), ("provider", provider));
            case SocialLoginOutcome.MemberSuspended:
                return this.LoginPageRedirect(("social", "error"), ("code", "suspended"));
            case SocialLoginOutcome.Failed:
                return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var member = outcome.Member!;
        var sessionId = await sessionStore.CreateAsync(member.Id, cancellationToken);
        var sessionPrincipal = MemberClaimsFactory.Build(member, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        await SessionCookie.SignInAsync(this.HttpContext, sessionPrincipal);
        await loginAttemptRecorder.RecordAsync(member.Id, null, sessionId, cancellationToken, provider);

        // 發起登入時已驗證過白名單，並存放在 state 權杖內（無法被瀏覽器竄改）；沒有指定時回到會員中心首頁。
        var returnUrl = result.Properties?.GetString(ReturnUrlItem);
        return this.Redirect(string.IsNullOrEmpty(returnUrl) ? this.MemberHomeUrl() : returnUrl);
    }

    private string MemberHomeUrl() =>
        new Uri(new Uri(configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login"), "/").ToString();

    private RedirectResult LoginPageRedirect(params (string Key, string Value)[] query)
    {
        var loginUrl = configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login";
        return this.Redirect(QueryHelpers.AddQueryString(loginUrl, query.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value))));
    }
}
