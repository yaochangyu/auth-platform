using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Social;
using IdentityApi.Validators;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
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
    IdentityApiDbContext dbContext,
    TimeProvider timeProvider,
    SessionStore sessionStore,
    LoginAttemptRecorder loginAttemptRecorder,
    TwoFactorGuard twoFactorGuard,
    IConfiguration configuration) : IdentityApiControllerBase
{
    private const string ReturnUrlItem = "returnUrl";
    private static readonly TimeSpan MinimumAuthDuration = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CallbackTicketLifetime = TimeSpan.FromMinutes(2);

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

        var allowHttp = !configuration.GetValue("Auth:RequireHttps", true);
        var stateReturnUrl = result.Properties?.GetString(ReturnUrlItem);
        var returnUrl = !string.IsNullOrEmpty(stateReturnUrl) && ReturnUrlPolicy.IsValid(stateReturnUrl, allowHttp, allowRelative: false) ? stateReturnUrl : null;
        return await this.CompleteLoginOrLinkAsync(provider, profile, returnUrl, result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem), cancellationToken);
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

        var result = await this.HttpContext.AuthenticateAsync(OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal;
        var subject = principal?.FindFirstValue(Claims.Subject);
        var allowHttp = !configuration.GetValue("Auth:RequireHttps", true);
        if (!result.Succeeded || principal is null || string.IsNullOrEmpty(subject)
            || !string.Equals(principal.FindFirstValue(Claims.Private.ProviderName), provider, StringComparison.OrdinalIgnoreCase))
        {
            if (result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem) is not null)
            {
                var failedReturn = result.Properties.GetString(ReturnUrlItem);
                var safeReturn = !string.IsNullOrEmpty(failedReturn) && ReturnUrlPolicy.IsValid(failedReturn, allowHttp, allowRelative: false) ? failedReturn : this.MemberHomeUrl();
                return this.SeeOther(QueryHelpers.AddQueryString(safeReturn, new Dictionary<string, string?> { ["social"] = "error", ["code"] = "failed" }));
            }

            return this.SeeOther(this.LoginPageUrl(("social", "error"), ("code", "failed")));
        }

        var stateReturnUrl = result.Properties?.GetString(ReturnUrlItem);
        var returnUrl = !string.IsNullOrEmpty(stateReturnUrl) && ReturnUrlPolicy.IsValid(stateReturnUrl, allowHttp, allowRelative: false) ? stateReturnUrl : null;
        var linkMemberRaw = result.Properties?.GetString(SocialIdentitiesController.LinkMemberItem);
        Guid? linkMemberId = Guid.TryParse(linkMemberRaw, out var parsedLinkMemberId) ? parsedLinkMemberId : null;

        var rawUserJson = this.Request.HasFormContentType ? this.Request.Form["user"].ToString() : null;
        var displayName = principal.FindFirstValue(Claims.Name) ?? TryParseAppleUserName(rawUserJson);
        var emailVerified = registered.TrustsEmailVerified && bool.TryParse(principal.FindFirstValue(Claims.EmailVerified), out var verified) && verified;
        var isPrivateEmail = ParseIsPrivateEmail(principal.FindFirstValue("is_private_email"));

        var ticket = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var tokenHash = HashCallbackTicket(ticket);
        var now = timeProvider.GetUtcNow();

        dbContext.SocialCallbackTickets.Add(new SocialCallbackTicket
        {
            Id = Guid.NewGuid(),
            TokenHash = tokenHash,
            Provider = provider,
            Subject = subject,
            Email = principal.FindFirstValue(Claims.Email),
            EmailVerified = emailVerified,
            IsPrivateEmail = isPrivateEmail,
            Name = displayName,
            ReturnUrl = returnUrl,
            LinkMemberId = linkMemberId,
            ExpiresAt = now.Add(CallbackTicketLifetime),
            CreatedAt = now,
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        return this.SeeOther($"/api/v1/auth/external/{provider}/callback/complete?ticket={Uri.EscapeDataString(ticket)}");
    }

    [HttpGet("{provider}/callback/complete")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> CompleteCallback(string provider, [FromQuery] string? ticket, CancellationToken cancellationToken)
    {
        this.SetNoCacheNoReferrerHeaders();
        if (string.IsNullOrWhiteSpace(ticket) || catalog.Find(provider) is null)
        {
            return this.LoginPageRedirect(("social", "error"), ("code", "failed"));
        }

        var tokenHash = HashCallbackTicket(ticket);
        var now = timeProvider.GetUtcNow();
        var consumedRows = await dbContext.SocialCallbackTickets
            .FromSqlInterpolated($"""
                UPDATE social_callback_tickets
                SET consumed_at = {now}
                WHERE token_hash = {tokenHash}
                  AND provider = {provider}
                  AND consumed_at IS NULL
                  AND expires_at > {now}
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var consumed = consumedRows.FirstOrDefault();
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

    private static string HashCallbackTicket(string ticket) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));

    // 缺失視為 false；存在但無法解析則保守視為 true，禁止自動綁定。
    private static bool ParseIsPrivateEmail(string? raw) =>
        raw is not null && (!bool.TryParse(raw, out var parsed) || parsed);

    private static string? TryParseAppleUserName(string? userJson)
    {
        if (string.IsNullOrWhiteSpace(userJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(userJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("name", out var nameEl)
                || nameEl.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var first = nameEl.TryGetProperty("firstName", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()?.Trim() : null;
            var last = nameEl.TryGetProperty("lastName", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString()?.Trim() : null;
            var parts = new[] { first, last }.Where(s => !string.IsNullOrEmpty(s)).ToArray();
            return parts.Length == 0 ? null : string.Join(' ', parts);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
