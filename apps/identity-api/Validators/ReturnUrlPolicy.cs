namespace IdentityApi.Validators;

// 登入完成後可回跳的網址白名單：本地相對路徑，或 .1111.com.tw 網域下的 https 網址。
// 密碼登入與社群登入共用同一套規則，避免兩條路徑的白名單漂移。
public static class ReturnUrlPolicy
{
    // 容器/本機環境沒有 TLS 終止（Auth:RequireHttps=false）時，回跳網址也是 http；正式環境維持只接受 https。
    // allowRelative：密碼登入的 returnUrl 由前端自己解析，可為本地相對路徑；
    // 社群登入的回呼發生在 identity-api 的主機，相對路徑語意不明，只接受絕對網址。
    public static bool IsValid(string? returnUrl, bool allowHttp, bool allowRelative = true)
    {
        if (string.IsNullOrEmpty(returnUrl))
        {
            return true;
        }

        // 瀏覽器會把 \ 當成 /，所以 "/\evil.com" 與 "//evil.com" 一樣是協定相對網址（開放重新導向）。
        if (returnUrl.StartsWith('/'))
        {
            return allowRelative && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.StartsWith("/\\", StringComparison.Ordinal);
        }

        if (Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp)))
        {
            if (allowHttp && uri.IsLoopback)
            {
                return true;
            }

            return uri.Host.Equals("1111.com.tw", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".1111.com.tw", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
