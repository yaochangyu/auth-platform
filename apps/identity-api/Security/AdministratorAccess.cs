using System.Security.Claims;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 管理員端點（#111）：只收 Bearer，且以資料庫現值為準，撤銷後未過期的 Access Token 立即失效。
// sid 對應的 Session 是否有效由 JwtBearer 的 OnTokenValidated 檢查（ADR-0012）；這裡要求一定要有 sid。
public static class AdministratorAccess
{
    public const string Policy = "Administrator";

    public const string Role = "admin";

    public static void Configure(AuthorizationPolicyBuilder policy) => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .RequireClaim("sid")
        .RequireClaim("role", Role)
        .RequireAssertion(async context =>
            context.User.FindAll("scope").SelectMany(claim => claim.Value.Split(' ')).Contains(AuthScopes.AdminApi)
            && Guid.TryParse(context.User.FindFirstValue("sub"), out var memberId)
            && context.Resource is HttpContext httpContext
            && await httpContext.RequestServices.GetRequiredService<IdentityApiDbContext>()
                .IsActiveAdministratorAsync(memberId, httpContext.RequestAborted));

    // AsNoTracking：呼叫端可能已追蹤同一筆會員，授權判斷一定要讀資料庫現值。
    public static Task<bool> IsActiveAdministratorAsync(this IdentityApiDbContext dbContext, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Members.AsNoTracking().AnyAsync(
            member => member.Id == memberId && member.Role == Role && member.Status == MemberStatus.Active, cancellationToken);
}
