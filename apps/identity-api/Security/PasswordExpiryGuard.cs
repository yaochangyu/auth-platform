using System.Security.Claims;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 目前這個 Session 是否受密碼到期限制：社群登入建立的 Session 不受影響。
public class PasswordExpiryGuard(IdentityApiDbContext dbContext, TimeProvider timeProvider, IConfiguration configuration)
{
    public const string ErrorType = "https://auth.1111.com.tw/errors/password-expired";
    public const string ErrorTitle = "密碼已到期，請先變更密碼";

    public async Task<bool> IsRestrictedAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var memberId))
        {
            return false;
        }

        var member = await dbContext.Members.AsNoTracking()
            .Where(candidate => candidate.Id == memberId)
            .Select(candidate => new { candidate.AuthSource, candidate.PasswordHash, candidate.PasswordChangedAt, candidate.CreatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        var hasPassword = member is not null && (member.AuthSource == AuthSources.Ldap || !string.IsNullOrEmpty(member.PasswordHash));
        if (member is null
            || !PasswordPolicy.IsExpired(PasswordPolicy.ExpiresAt(hasPassword, member.PasswordChangedAt, member.CreatedAt), timeProvider.GetUtcNow()))
        {
            return false;
        }

        var social = Guid.TryParse(principal.FindFirstValue(SessionClaimTypes.ClaimType), out var sessionId)
            && await dbContext.Sessions.AnyAsync(session => session.Id == sessionId && session.AuthMethod == SessionAuthMethods.Social, cancellationToken);
        return !social;
    }

    // member-web 的強制變更頁，帶回原本要去的網址。
    public string PageUrl(string returnUrl) => Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
        configuration["Auth:MemberPasswordExpiredUrl"] ?? "https://member.1111.com.tw/password-expired", "returnUrl", returnUrl);
}

// 到期期間擋下的敏感操作（改 Email、手機、二階段驗證、社群綁定），避免直接呼叫 API 繞過到期。
[AttributeUsage(AttributeTargets.Method)]
public sealed class BlockWhenPasswordExpiredAttribute() : TypeFilterAttribute(typeof(Filter))
{
    private sealed class Filter(PasswordExpiryGuard guard) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (!await guard.IsRestrictedAsync(context.HttpContext.User, context.HttpContext.RequestAborted))
            {
                await next();
                return;
            }

            context.Result = new ObjectResult(new ProblemDetails
            {
                Type = PasswordExpiryGuard.ErrorType,
                Title = PasswordExpiryGuard.ErrorTitle,
                Status = StatusCodes.Status403Forbidden,
            })
            { StatusCode = StatusCodes.Status403Forbidden, ContentTypes = { "application/problem+json" } };
        }
    }
}
