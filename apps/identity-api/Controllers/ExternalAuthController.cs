using System.Diagnostics;
using IdentityApi.Entities;
using System.Security.Claims;
using IdentityApi.Handlers;
using IdentityApi.Security;
using IdentityApi.Social;
using IdentityApi.Validators;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Client.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Controllers;

public record SocialProviderListResponse(IReadOnlyList<string> Providers);

public record CompleteSocialSignupRequest(string? Ticket, string? Email);

public record VerifySocialSignupRequest(string? Ticket, string? Email, string? Code);

public record SocialSignupResponse(string? ReturnUrl);

[ApiController]
[AllowAnonymous]
[Route("api/v1/auth/external")]
public class ExternalAuthController(
    SocialProviderCatalog catalog,
    SocialLoginHandler socialLoginHandler,
    SocialSignupHandler socialSignupHandler,
    SocialIdentityHandler socialIdentityHandler,
    SessionStore sessionStore,
    LoginAttemptRecorder loginAttemptRecorder,
    TwoFactorGuard twoFactorGuard,
    IConfiguration configuration) : IdentityApiControllerBase
{
    private const string ReturnUrlItem = "returnUrl";
    private static readonly TimeSpan MinimumAuthDuration = TimeSpan.FromMilliseconds(500);

    [HttpGet("providers")]
    [ProducesResponseType(typeof(SocialProviderListResponse), StatusCodes.Status200OK)]
    public IActionResult ListProviders() => this.Ok(new SocialProviderListResponse([.. catalog.Providers.Select(provider => provider.Name)]));

    [HttpGet("{provider}/login")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult Login(string provider, [FromQuery] string? returnUrl)
    {
        var registered = catalog.Find(provider);
        if (registered is null)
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
            [OpenIddictClientAspNetCoreConstants.Properties.ProviderName] = registered.RegistrationName,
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
            || !string.Equals(principal.FindFirstValue(Claims.Private.ProviderName), provider, StringComparison.OrdinalIgnoreCase))
        {
            // 綁定流程失敗（例如在提供者端取消）：回到發起綁定的頁面，而不是登入頁。
            if (result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem) is not null)
            {
                var failedReturn = result.Properties.GetString(ReturnUrlItem);
                var safeReturn = !string.IsNullOrEmpty(failedReturn) && ReturnUrlPolicy.IsValid(failedReturn, !configuration.GetValue("Auth:RequireHttps", true), allowRelative: false) ? failedReturn : this.MemberHomeUrl();
                return this.LinkResultRedirect(safeReturn, ("social", "error"), ("code", "failed"));
            }

            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var profile = new SocialProfile(
            provider,
            subject,
            principal.FindFirstValue(Claims.Email),
            catalog.Find(provider)!.TrustsEmailVerified && bool.TryParse(principal.FindFirstValue(Claims.EmailVerified), out var verified) && verified,
            principal.FindFirstValue(Claims.Name));

        // 發起登入時已驗證過白名單，並存放在 state 權杖內（無法被瀏覽器竄改）；回呼時仍再驗一次（縱深防禦），不符合就視為沒有指定。
        var allowHttp = !configuration.GetValue("Auth:RequireHttps", true);
        var stateReturnUrl = result.Properties?.GetString(ReturnUrlItem);
        var returnUrl = !string.IsNullOrEmpty(stateReturnUrl) && ReturnUrlPolicy.IsValid(stateReturnUrl, allowHttp, allowRelative: false) ? stateReturnUrl : null;

        // 已登入會員發起的「綁定」流程：回呼綁到目前會員，不走登入。
        if (result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem) is { } linkMemberId)
        {
            var linkTarget = returnUrl ?? this.MemberHomeUrl();
            var currentMember = await this.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var currentMemberId = currentMember.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!currentMember.Succeeded || !Guid.TryParse(currentMemberId, out var sessionMemberId) || !Guid.TryParse(linkMemberId, out var startedMemberId) || sessionMemberId != startedMemberId)
            {
                return this.LinkResultRedirect(linkTarget, ("social", "error"), ("code", "failed"));
            }

            if (await twoFactorGuard.IsRestrictedAsync(sessionMemberId, cancellationToken))
            {
                return this.Redirect(twoFactorGuard.PageUrl());
            }

            return await socialIdentityHandler.LinkAsync(sessionMemberId, profile, cancellationToken) switch
            {
                LinkSocialOutcome.Linked => this.LinkResultRedirect(linkTarget, ("social", "linked"), ("provider", provider)),
                LinkSocialOutcome.AlreadyLinked => this.LinkResultRedirect(linkTarget, ("social", "error"), ("code", "already-linked")),
                _ => this.LinkResultRedirect(linkTarget, ("social", "error"), ("code", "failed")),
            };
        }

        var outcome = await socialLoginHandler.HandleAsync(profile, returnUrl, this.Request.Cookies[TrustedDeviceCookie.Name], cancellationToken);
        switch (outcome.Outcome)
        {
            case SocialLoginOutcome.TwoFactorRequired:
                var query = new List<(string, string)> { ("social", "two-factor"), ("challengeToken", outcome.Challenge!.ChallengeToken) };
                if (returnUrl is not null)
                {
                    query.Add(("returnUrl", returnUrl));
                }

                return this.LoginPageRedirect([.. query]);
            case SocialLoginOutcome.LinkRequired:
                return this.LoginPageRedirect(("social", "link-required"), ("provider", provider));
            case SocialLoginOutcome.MemberSuspended:
                return this.LoginPageRedirect(("social", "error"), ("code", "suspended"));
            case SocialLoginOutcome.EmailRequired:
                var issued = await socialSignupHandler.IssueTicketAsync(profile, returnUrl, cancellationToken);
                this.Response.Cookies.Append(SocialSignupHandler.NonceCookieName(issued.Ticket), issued.Nonce, new CookieOptions
                {
                    HttpOnly = true,
                    Secure = configuration.GetValue("Auth:RequireHttps", true),
                    SameSite = SameSiteMode.Lax,
                    Path = "/api/v1/auth/external",
                    MaxAge = SocialSignupHandler.TicketLifetime,
                    IsEssential = true,
                });
                var emailRequiredQuery = new List<(string, string)> { ("social", "email-required"), ("ticket", issued.Ticket) };
                if (returnUrl is not null)
                {
                    emailRequiredQuery.Add(("returnUrl", returnUrl));
                }

                return this.LoginPageRedirect([.. emailRequiredQuery]);
            case SocialLoginOutcome.Failed:
                return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var member = outcome.Member!;
        var sessionId = await sessionStore.CreateAsync(member.Id, SessionAuthMethods.Social, cancellationToken);
        var sessionPrincipal = MemberClaimsFactory.Build(member, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        await SessionCookie.SignInAsync(this.HttpContext, sessionPrincipal);
        await loginAttemptRecorder.RecordAsync(member.Id, null, sessionId, cancellationToken, provider);

        return this.Redirect(returnUrl ?? this.MemberHomeUrl());
    }

    [HttpPost("complete")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> CompleteSignup(CompleteSocialSignupRequest request, CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var result = await socialSignupHandler.SendCodeAsync(request.Ticket ?? string.Empty, this.SignupNonce(request.Ticket), request.Email, cancellationToken);
        if (result.Outcome is SocialSignupOutcome.Ok or SocialSignupOutcome.RateLimited)
        {
            var remaining = MinimumAuthDuration - Stopwatch.GetElapsedTime(startedAt);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining + TimeSpan.FromMilliseconds(5), cancellationToken);
            }
        }
        switch (result.Outcome)
        {
            case SocialSignupOutcome.Ok:
                return this.Accepted();
            case SocialSignupOutcome.EmailTaken:
                return this.Problem(type: "https://auth.1111.com.tw/errors/email-taken", title: "此社群帳號已建立過會員", statusCode: StatusCodes.Status409Conflict);
            case SocialSignupOutcome.RateLimited:
                this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
                return this.Problem(type: "https://auth.1111.com.tw/errors/email-otp-rate-limited", title: "Email 驗證碼每分鐘最多寄送 1 封，請稍後再試", statusCode: StatusCodes.Status429TooManyRequests);
            case SocialSignupOutcome.InvalidEmail:
                return this.Problem(type: "https://auth.1111.com.tw/errors/invalid-email", title: "Email 格式不正確", statusCode: StatusCodes.Status400BadRequest);
            default:
                return this.InvalidTicketProblem();
        }
    }

    [HttpPost("complete/verify")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(SocialSignupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> VerifySignup(VerifySocialSignupRequest request, CancellationToken cancellationToken)
    {
        var result = await socialSignupHandler.VerifyAsync(request.Ticket ?? string.Empty, this.SignupNonce(request.Ticket), request.Email, request.Code, cancellationToken);
        switch (result.Outcome)
        {
            case SocialSignupOutcome.Ok:
                var sessionId = await sessionStore.CreateAsync(result.Member!.Id, SessionAuthMethods.Social, cancellationToken);
                var principal = MemberClaimsFactory.Build(result.Member, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
                await SessionCookie.SignInAsync(this.HttpContext, principal);
                await loginAttemptRecorder.RecordAsync(result.Member.Id, null, sessionId, cancellationToken, result.Provider!);
                return this.Ok(new SocialSignupResponse(result.ReturnUrl));
            case SocialSignupOutcome.EmailTaken:
                return this.Problem(type: "https://auth.1111.com.tw/errors/email-taken", title: "此 Email 或社群帳號已被使用", statusCode: StatusCodes.Status409Conflict);
            default:
                return this.InvalidTicketProblem();
        }
    }

    private string? SignupNonce(string? ticket) =>
        string.IsNullOrEmpty(ticket) ? null : this.Request.Cookies[SocialSignupHandler.NonceCookieName(ticket)];

    private ObjectResult InvalidTicketProblem() =>
        this.Problem(type: "https://auth.1111.com.tw/errors/invalid-signup-ticket", title: "票證或驗證碼無效、已過期或已使用", statusCode: StatusCodes.Status400BadRequest);

    private string MemberHomeUrl() =>
        new Uri(new Uri(configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login"), "/").ToString();

    private RedirectResult LinkResultRedirect(string target, params (string Key, string Value)[] query) =>
        this.Redirect(QueryHelpers.AddQueryString(target, query.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value))));

    private RedirectResult LoginPageRedirect(params (string Key, string Value)[] query)
    {
        var loginUrl = configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login";
        return this.Redirect(QueryHelpers.AddQueryString(loginUrl, query.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value))));
    }
}
