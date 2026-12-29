using System.Security.Claims;
using IdentityApi.Domain;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Security;
using IdentityApi.Social;
using IdentityApi.Validators;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Client.AspNetCore;

namespace IdentityApi.Controllers;

public record SocialIdentityDto(string Provider, DateTimeOffset LinkedAt, DateTimeOffset? LastLoginAt);

public record SocialIdentityListResponse(IReadOnlyList<SocialIdentityDto> Items, bool HasPassword);

public record UnlinkSocialIdentityRequest(string? CurrentPassword);

// 會員中心的「已綁定社群帳號」管理。只有第一方 Cookie 可以呼叫（Bearer 一律 403）。
[ApiController]
[Authorize(Policy = "FirstPartyOnly")]
[Route("api/v1/member/social-identities")]
public class SocialIdentitiesController(
    SocialProviderCatalog catalog,
    SocialIdentityHandler socialIdentityHandler,
    PasswordReentryGuard passwordGuard,
    IdentityApiDbContext dbContext,
    IConfiguration configuration) : IdentityApiControllerBase
{
    public const string LinkMemberItem = "linkMemberId";

    [HttpGet]
    [ProducesResponseType(typeof(SocialIdentityListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var memberId = this.CurrentMemberId();
        var items = await dbContext.ExternalIdentities.AsNoTracking()
            .Where(identity => identity.MemberId == memberId)
            .OrderBy(identity => identity.LinkedAt)
            .Select(identity => new SocialIdentityDto(identity.Provider, identity.LinkedAt, identity.LastLoginAt))
            .ToListAsync(cancellationToken);
        var hasPassword = await dbContext.Members.AsNoTracking().AnyAsync(
            member => member.Id == memberId && (member.AuthSource == AuthSources.Ldap || (member.PasswordHash != null && member.PasswordHash != string.Empty)),
            cancellationToken);
        return this.Ok(new SocialIdentityListResponse(items, hasPassword));
    }

    [HttpGet("{provider}/link")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> StartLink(string provider, [FromQuery] string? returnUrl, [FromServices] PasswordExpiryGuard expiryGuard, CancellationToken cancellationToken)
    {
        var registered = catalog.Find(provider);
        if (registered is null)
        {
            return this.Problem(type: "https://auth.1111.com.tw/errors/social-provider-not-found", title: "社群登入提供者不存在或未啟用", statusCode: StatusCodes.Status404NotFound);
        }

        if (!ReturnUrlPolicy.IsValid(returnUrl, !configuration.GetValue("Auth:RequireHttps", true), allowRelative: false))
        {
            return this.Problem(type: "https://auth.1111.com.tw/errors/invalid-return-url", title: "returnUrl 須為 .1111.com.tw 網域下的絕對網址", statusCode: StatusCodes.Status400BadRequest);
        }

        // #125 §5.11：LDAP 員工帳號禁止綁定社群帳號。
        var isLdap = await dbContext.Members.AsNoTracking()
            .AnyAsync(member => member.Id == this.CurrentMemberId() && member.AuthSource == AuthSources.Ldap, cancellationToken);
        if (isLdap)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/employee-account-not-allowed",
                title: "員工帳號不支援社群登入與綁定",
                statusCode: StatusCodes.Status403Forbidden);
        }

        // 這是瀏覽器導覽：密碼到期時導向強制變更頁，而不是回 JSON（#113）。
        if (await expiryGuard.IsRestrictedAsync(this.User, cancellationToken))
        {
            return this.Redirect(expiryGuard.PageUrl(returnUrl!));
        }

        // 發起綁定的會員放進（加密簽章的）state；回呼時必須仍是同一位會員登入中，才會綁定。
        var properties = new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictClientAspNetCoreConstants.Properties.ProviderName] = registered.RegistrationName,
            ["returnUrl"] = returnUrl,
            [LinkMemberItem] = this.CurrentMemberId().ToString("N"),
        });
        return this.Challenge(properties, OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
    }

    [HttpDelete("{provider}")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Unlink(string provider, UnlinkSocialIdentityRequest request, CancellationToken cancellationToken)
    {
        // 需要目前密碼：沒有密碼丟 PasswordNotSetException（400）、輸錯與其他敏感操作共用退避（429）與帳號累計（403）。
        var member = await dbContext.Members.SingleOrDefaultAsync(candidate => candidate.Id == this.CurrentMemberId(), cancellationToken);
        if (member is null || !await passwordGuard.VerifyAsync(member, request.CurrentPassword ?? string.Empty, cancellationToken))
        {
            return this.Problem(type: "https://auth.1111.com.tw/errors/invalid-credentials", title: "目前密碼不正確", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!await socialIdentityHandler.UnlinkAsync(member.Id, provider.ToLowerInvariant(), cancellationToken))
        {
            return this.Problem(type: "https://auth.1111.com.tw/errors/social-identity-not-linked", title: "尚未綁定該社群帳號", statusCode: StatusCodes.Status404NotFound);
        }

        return this.NoContent();
    }

    private Guid CurrentMemberId() =>
        Guid.TryParse(this.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? this.User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;
}
