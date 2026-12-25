using System.Security.Claims;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// #123：super_admin 未啟用任何第二因子前，只能做設定二階段驗證所需的事。以資料庫現值為準。
public class TwoFactorGuard(IdentityApiDbContext dbContext, IConfiguration configuration)
{
    public const string ErrorType = "https://auth.1111.com.tw/errors/two-factor-required";
    public const string ErrorTitle = "超級管理員須先啟用二階段驗證";

    public Task<bool> IsRestrictedAsync(Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Members.AsNoTracking().AnyAsync(
            member => member.Id == memberId && member.Role == MemberRoles.SuperAdmin
                && !dbContext.TwoFactorCredentials.Any(credential => credential.MemberId == member.Id && credential.EnabledAt != null)
                && !dbContext.EmailOtpFactors.Any(factor => factor.MemberId == member.Id),
            cancellationToken);

    public Task<bool> IsRestrictedAsync(ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var memberId)
            ? this.IsRestrictedAsync(memberId, cancellationToken)
            : Task.FromResult(false);

    // member-web 的二階段驗證設定頁。
    public string PageUrl() => configuration["Auth:MemberTwoFactorUrl"] ?? "https://member.1111.com.tw/two-factor";
}

// 受限期間仍可呼叫的 Cookie 端點。
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowWithoutTwoFactorAttribute : Attribute;

// 預設拒絕、明列放行。用授權 Filter：要早於參數驗證，否則寫入端點會先回 400。
// 只管需要登入的 Cookie 端點；匿名端點與 Bearer（管理端點另由授權政策檢查）不受影響。
public sealed class TwoFactorRequiredFilter(TwoFactorGuard guard, PasswordExpiryGuard expiryGuard) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var httpContext = context.HttpContext;
        var metadata = httpContext.GetEndpoint()?.Metadata;
        if (context.Result is not null
            || httpContext.User.Identity?.AuthenticationType != CookieAuthenticationDefaults.AuthenticationScheme
            || metadata?.GetMetadata<IAuthorizeData>() is null
            || metadata.GetMetadata<IAllowAnonymous>() is not null
            || metadata.GetMetadata<AllowWithoutTwoFactorAttribute>() is not null
            || !await guard.IsRestrictedAsync(httpContext.User, httpContext.RequestAborted))
        {
            return;
        }

        // 密碼到期先於二階段驗證：到期時連設定二階段驗證都被擋。
        var expired = await expiryGuard.IsRestrictedAsync(httpContext.User, httpContext.RequestAborted);
        context.Result = new ObjectResult(new ProblemDetails
        {
            Type = expired ? PasswordExpiryGuard.ErrorType : TwoFactorGuard.ErrorType,
            Title = expired ? PasswordExpiryGuard.ErrorTitle : TwoFactorGuard.ErrorTitle,
            Status = StatusCodes.Status403Forbidden,
        })
        { StatusCode = StatusCodes.Status403Forbidden, ContentTypes = { "application/problem+json" } };
    }
}
