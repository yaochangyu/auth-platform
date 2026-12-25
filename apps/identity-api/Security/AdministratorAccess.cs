using System.Security.Claims;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

// 管理員端點（#111，#123 起僅限 super_admin）：只收 Bearer，且以資料庫現值為準，降級後未過期的 Access Token 立即失效。
// sid 對應的 Session 是否有效由 JwtBearer 的 OnTokenValidated 檢查（ADR-0012）；這裡要求一定要有 sid。
public static class AdministratorAccess
{
    public const string Policy = "Administrator";
    public const string MemberManagementPolicy = "MemberManagement";

    public static void Configure(AuthorizationPolicyBuilder policy) => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .RequireClaim("sid")
        .RequireClaim("role", MemberRoles.SuperAdmin)
        .RequireAssertion(async context =>
            context.User.FindAll("scope").SelectMany(claim => claim.Value.Split(' ')).Contains(AuthScopes.AdminApi)
            && Guid.TryParse(context.User.FindFirstValue("sub"), out var memberId)
            && context.Resource is HttpContext httpContext
            && await httpContext.RequestServices.GetRequiredService<IdentityApiDbContext>()
                .IsActiveSuperAdminAsync(memberId, httpContext.RequestAborted));

    public static void ConfigureMemberManagement(AuthorizationPolicyBuilder policy) => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .RequireClaim("sid")
        .RequireClaim("role", MemberRoles.Admin, MemberRoles.SuperAdmin)
        .RequireAssertion(async context =>
            context.User.FindAll("scope").SelectMany(claim => claim.Value.Split(' ')).Contains(AuthScopes.AdminApi)
            && Guid.TryParse(context.User.FindFirstValue("sub"), out var memberId)
            && context.Resource is HttpContext httpContext
            && await httpContext.RequestServices.GetRequiredService<IdentityApiDbContext>()
                .IsActiveAdminOrSuperAdminAsync(memberId, httpContext.RequestAborted));

    // 「啟用中、super_admin、已啟用二階段驗證」的唯一判斷來源：授權政策與角色鎖內的重查都用它。
    // AsNoTracking：呼叫端可能已追蹤同一筆會員，授權判斷一定要讀資料庫現值。
    public static Task<bool> IsActiveSuperAdminAsync(this IdentityApiDbContext dbContext, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Members.AsNoTracking().AnyAsync(
            member => member.Id == memberId && member.Role == MemberRoles.SuperAdmin && member.Status == MemberStatus.Active
                && (dbContext.TwoFactorCredentials.Any(credential => credential.MemberId == member.Id && credential.EnabledAt != null)
                    || dbContext.EmailOtpFactors.Any(factor => factor.MemberId == member.Id)),
            cancellationToken);

    // 停權／復權專用（#124）：啟用中的 admin，或啟用中且已啟用二階段驗證的 super_admin。
    public static Task<bool> IsActiveAdminOrSuperAdminAsync(this IdentityApiDbContext dbContext, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Members.AsNoTracking().AnyAsync(
            member => member.Id == memberId && member.Status == MemberStatus.Active
                && (member.Role == MemberRoles.Admin
                    || (member.Role == MemberRoles.SuperAdmin
                        && (dbContext.TwoFactorCredentials.Any(credential => credential.MemberId == member.Id && credential.EnabledAt != null)
                            || dbContext.EmailOtpFactors.Any(factor => factor.MemberId == member.Id)))),
            cancellationToken);
}
