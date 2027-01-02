using System.Diagnostics;
using System.Security.Claims;
using IdentityApi.Entities;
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
    SocialCallbackHandler socialCallbackHandler,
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
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Callback(string provider, CancellationToken cancellationToken)
    {
        var registered = catalog.Find(provider);
        if (registered is null || registered.Apple is not null)
        {
            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var auth = await this.AuthenticateCallbackAsync(provider);
        if (!auth.Succeeded)
        {
            return this.Redirect(auth.FailureRedirectUrl!);
        }

        var principal = auth.Principal!;
        var profile = new SocialProfile(
            provider,
            auth.Subject!,
            principal.FindFirstValue(Claims.Email),
            registered.TrustsEmailVerified && bool.TryParse(principal.FindFirstValue(Claims.EmailVerified), out var verified) && verified,
            principal.FindFirstValue(Claims.Name));

        return await this.CompleteLoginOrLinkAsync(provider, profile, auth.ReturnUrl, auth.LinkMemberIdRaw, cancellationToken);
    }

    [HttpPost("{provider}/callback")]
    [ProducesResponseType(StatusCodes.Status303SeeOther)]
    public async Task<IActionResult> CallbackPost(string provider, CancellationToken cancellationToken)
    {
        this.SetNoCacheNoReferrerHeaders();
        var registered = catalog.Find(provider);
        if (registered is null || registered.Apple is null)
        {
            return this.SeeOther(this.LoginPageUrl(("social", "error"), ("code", "failed")));
        }

        var auth = await this.AuthenticateCallbackAsync(provider);
        if (!auth.Succeeded)
        {
            return this.SeeOther(auth.FailureRedirectUrl!);
        }

        var principal = auth.Principal!;
        Guid? linkMemberId = Guid.TryParse(auth.LinkMemberIdRaw, out var parsedLinkMemberId) ? parsedLinkMemberId : null;
        var rawUserJson = this.Request.HasFormContentType ? this.Request.Form["user"].ToString() : null;
        var claimName = principal.FindFirstValue(Claims.Name);
        var displayName = string.IsNullOrWhiteSpace(claimName) ? SocialCallbackHandler.TryParseAppleUserName(rawUserJson) : claimName;
        var emailVerified = registered.TrustsEmailVerified && bool.TryParse(principal.FindFirstValue(Claims.EmailVerified), out var verified) && verified;
        var isPrivateEmail = SocialCallbackHandler.ParseIsPrivateEmail(principal.FindFirstValue("is_private_email"));

        var ticket = await socialCallbackHandler.IssueAsync(
            provider,
            auth.Subject!,
            principal.FindFirstValue(Claims.Email),
            emailVerified,
            isPrivateEmail,
            displayName,
            auth.ReturnUrl,
            linkMemberId,
            cancellationToken);

        return this.SeeOther($"/api/v1/auth/external/{provider}/callback/complete?ticket={Uri.EscapeDataString(ticket)}");
    }

    [HttpGet("{provider}/callback/complete")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> CompleteCallback(string provider, [FromQuery] string? ticket, CancellationToken cancellationToken)
    {
        this.SetNoCacheNoReferrerHeaders();
        if (string.IsNullOrWhiteSpace(ticket) || catalog.Find(provider) is null)
        {
            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var consumed = await socialCallbackHandler.ConsumeAsync(provider, ticket, cancellationToken);
        if (consumed is null)
        {
            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var profile = new SocialProfile(
            provider,
            consumed.Subject,
            consumed.Email,
            consumed.EmailVerified,
            consumed.Name,
            consumed.IsPrivateEmail);

        return await this.CompleteLoginOrLinkAsync(provider, profile, consumed.ReturnUrl, consumed.LinkMemberId?.ToString("N"), cancellationToken);
    }

    private sealed record CallbackAuthResult(
        bool Succeeded,
        ClaimsPrincipal? Principal = null,
        string? Subject = null,
        string? ReturnUrl = null,
        string? LinkMemberIdRaw = null,
        string? FailureRedirectUrl = null);

    private async Task<CallbackAuthResult> AuthenticateCallbackAsync(string provider)
    {
        var result = await this.HttpContext.AuthenticateAsync(OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal;
        var subject = principal?.FindFirstValue(Claims.Subject);
        var allowHttp = !configuration.GetValue("Auth:RequireHttps", true);
        var stateReturnUrl = result.Properties?.GetString(ReturnUrlItem);
        var safeReturnUrl = !string.IsNullOrEmpty(stateReturnUrl) && ReturnUrlPolicy.IsValid(stateReturnUrl, allowHttp, allowRelative: false) ? stateReturnUrl : null;
        var linkMemberRaw = result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem);

        if (!result.Succeeded || principal is null || string.IsNullOrEmpty(subject)
            || !string.Equals(principal.FindFirstValue(Claims.Private.ProviderName), provider, StringComparison.OrdinalIgnoreCase))
        {
            var failureUrl = linkMemberRaw is not null
                ? QueryHelpers.AddQueryString(safeReturnUrl ?? this.MemberHomeUrl(), new Dictionary<string, string?> { ["social"] = "error", ["code"] = "failed" })
                : this.LoginPageUrl(("social", "error"), ("code", "failed"));
            return new CallbackAuthResult(false, FailureRedirectUrl: failureUrl);
        }

        return new CallbackAuthResult(true, principal, subject, safeReturnUrl, linkMemberRaw);
    }

    private async Task<IActionResult> CompleteLoginOrLinkAsync(string provider, SocialProfile profile, string? returnUrl, string? linkMemberId, CancellationToken cancellationToken)
    {
        // 已登入會員發起的「綁定」流程：回呼綁到目前會員，不走登入。
        if (linkMemberId is not null)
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
                var challenge = outcome.Challenge!;
                var query = new List<(string, string)>
                {
                    ("social", "two-factor"),
                    ("challengeToken", challenge.ChallengeToken),
                    ("methods", string.Join(",", challenge.Methods)),
                    ("defaultMethod", challenge.DefaultMethod),
                };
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
            await EnsureMinimumDurationAsync(startedAt, MinimumAuthDuration, cancellationToken);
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

    private RedirectResult LoginPageRedirect(params (string Key, string Value)[] query) =>
        this.Redirect(this.LoginPageUrl(query));

    private string LoginPageUrl(params (string Key, string Value)[] query)
    {
        var loginUrl = configuration["Auth:MemberLoginUrl"] ?? "https://member.1111.com.tw/login";
        return QueryHelpers.AddQueryString(loginUrl, query.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)));
    }

    private StatusCodeResult SeeOther(string location)
    {
        this.Response.Headers.Location = location;
        return this.StatusCode(StatusCodes.Status303SeeOther);
    }

    private void SetNoCacheNoReferrerHeaders()
    {
        this.Response.Headers.CacheControl = "no-store";
        this.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
