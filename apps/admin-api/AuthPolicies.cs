using System.Security.Claims;
using AdminApi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace AdminApi;

public static class AuthPolicies
{
    public const string Admin = "Admin";

    // 只有 auth-server 授權給 admin-web 的 Token 帶有此範疇；第三方應用程式取得的會員 Token 不能存取管理功能。
    public const string AdminApiScope = "admin_api";

    public const string AdminRole = "admin";

    // 僅限管理員：Token 需帶 admin_api 範疇、role 為 admin、sid；且以資料庫現值為準（#111），
    // 撤銷管理員（角色改回、Session 全撤銷）後，未過期的 Access Token 立即失效，再次指派也不會恢復。
    public static void ConfigureAdmin(AuthorizationPolicyBuilder policy) => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(async context =>
            context.User.FindFirstValue("scope")?.Split(' ').Contains(AdminApiScope) == true
            && context.User.FindFirstValue("role") == AdminRole
            && Guid.TryParse(context.User.FindFirstValue("sub"), out var memberId)
            && Guid.TryParse(context.User.FindFirstValue("sid"), out var sessionId)
            && context.Resource is HttpContext httpContext
            && await IsActiveAdminSessionAsync(
                httpContext.RequestServices.GetRequiredService<AdminApiDbContext>(), memberId, sessionId, httpContext.RequestAborted));

    // members、sessions 由 identity-api 的 migration 建立（兩服務共用資料庫）；status 1 = MemberStatus.Active。
    private static Task<bool> IsActiveAdminSessionAsync(AdminApiDbContext dbContext, Guid memberId, Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<bool>(
                $"""
                 select exists(
                     select 1 from members m join sessions s on s.member_id = m.id
                     where m.id = {memberId} and m.role = {AdminRole} and m.status = 1 and s.id = {sessionId} and s.revoked_at is null) as "Value"
                 """)
            .SingleAsync(cancellationToken);
}
