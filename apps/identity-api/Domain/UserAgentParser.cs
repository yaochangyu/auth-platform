namespace IdentityApi.Domain;

public record DeviceInfo(string DeviceType, string OperatingSystem, string Browser);

// ponytail: 只解析登入紀錄需要的三個粗粒度欄位，不引入第三方套件。順序重要（Edge、iOS Chrome 的 UA 都含 Safari 字樣）。
public static class UserAgentParser
{
    public static DeviceInfo Parse(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return new DeviceInfo("unknown", "unknown", "unknown");
        }

        var ua = userAgent;
        var os = Has(ua, "iPhone") || Has(ua, "iPad") || Has(ua, "iPod") ? "iOS"
            : Has(ua, "Android") ? "Android"
            : Has(ua, "Windows") ? "Windows"
            : Has(ua, "Macintosh") || Has(ua, "Mac OS X") ? "macOS"
            : Has(ua, "Linux") ? "Linux"
            : "unknown";

        var device = Has(ua, "iPad") || (Has(ua, "Android") && !Has(ua, "Mobile")) ? "tablet"
            : Has(ua, "Mobile") || Has(ua, "iPhone") ? "mobile"
            : os is "Windows" or "macOS" or "Linux" ? "desktop"
            : "unknown";

        var browser = Has(ua, "Edg/") || Has(ua, "EdgA/") || Has(ua, "EdgiOS/") ? "Edge"
            : Has(ua, "Firefox/") || Has(ua, "FxiOS/") ? "Firefox"
            : Has(ua, "Chrome/") || Has(ua, "CriOS/") ? "Chrome"
            : Has(ua, "Safari/") ? "Safari"
            : "other";

        return new DeviceInfo(device, os, browser);
    }

    private static bool Has(string source, string value) => source.Contains(value, StringComparison.Ordinal);
}
