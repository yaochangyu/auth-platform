using System.Security.Claims;
using IdentityApi.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace IdentityApi.Security;

public static class SessionCookie
{
    // 持久 Cookie，期限與 Session 滑動期限一致（14 天）。
    public static async Task SignInAsync(HttpContext httpContext, ClaimsPrincipal principal)
    {
        // 同一瀏覽器只保留一個登入（openldap-integration.md §5.2）：換成另一位會員時撤銷舊 Session。
        // 明確讀 Cookie 方案：請求帶 Bearer 標頭時，預設方案（HttpContext.User）看的是 JWT。
        var previous = (await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)).Principal;
        if (previous is not null
            && previous.FindFirstValue(ClaimTypes.NameIdentifier) != principal.FindFirstValue(ClaimTypes.NameIdentifier)
            && Guid.TryParse(previous.FindFirstValue(SessionClaimTypes.ClaimType), out var previousSessionId))
        {
            await httpContext.RequestServices.GetRequiredService<SessionStore>().RevokeAsync(previousSessionId, httpContext.RequestAborted);
        }

        var now = httpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var properties = new AuthenticationProperties { IsPersistent = true, ExpiresUtc = now + SessionPolicy.IdleTimeout };
        await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
    }
}
