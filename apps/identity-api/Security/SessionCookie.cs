using System.Security.Claims;
using IdentityApi.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace IdentityApi.Security;

public static class SessionCookie
{
    // 持久 Cookie，期限與 Session 滑動期限一致（14 天）。
    public static Task SignInAsync(HttpContext httpContext, ClaimsPrincipal principal)
    {
        var now = httpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var properties = new AuthenticationProperties { IsPersistent = true, ExpiresUtc = now + SessionPolicy.IdleTimeout };
        return httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
    }
}
