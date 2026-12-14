namespace IdentityApi.Security;

public static class TrustedDeviceCookie
{
    public const string Name = "trusted_device";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    // 獨立於 Session Cookie 的長效 Cookie：只送到登入相關路徑，效期固定 30 天、不續期。
    public static void Append(HttpContext httpContext, string rawToken, DateTimeOffset expires)
    {
        var configuration = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        // 不設 Domain（host-only）：只有發出它的 identity-api 主機會讀取，不暴露給其他子網域。
        httpContext.Response.Cookies.Append(Name, rawToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = configuration.GetValue("Auth:RequireHttps", true),
            SameSite = SameSiteMode.Lax,
            Path = "/api/v1/auth",
            Expires = expires,
        });
    }
}
