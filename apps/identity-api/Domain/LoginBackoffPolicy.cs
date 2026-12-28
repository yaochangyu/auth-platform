using System.Net;
using System.Net.Sockets;

namespace IdentityApi.Domain;

// 登入失敗退避與帳號累計停用規則的唯一出處（docs/specs/login-backoff.md）：純函式，不碰資料庫與時鐘。
public static class LoginBackoffPolicy
{
    public const int DisableThreshold = 100;

    // 密碼登入停用後，第二因子跨 IP 的失敗上限。
    public const int SecondFactorSuspendThreshold = 10;

    public static readonly TimeSpan IdleReset = TimeSpan.FromHours(24);

    public static readonly TimeSpan UnknownAccountRetention = TimeSpan.FromDays(30);

    public static TimeSpan Delay(int failedCount) => failedCount switch
    {
        < 4 => TimeSpan.Zero,
        4 => TimeSpan.FromSeconds(5),
        5 => TimeSpan.FromSeconds(30),
        _ => TimeSpan.FromMinutes(5),
    };

    // 時鐘回撥會讓剩餘等待超過規定長度：放行時間取「原值」與「現在＋規定長度」較早者（#208）。
    public static DateTimeOffset EffectiveRetryAt(DateTimeOffset retryAt, int failedCount, DateTimeOffset now)
    {
        var latest = now + Delay(failedCount);
        return retryAt < latest ? retryAt : latest;
    }

    // 這一次失敗是該來源的第幾次：閒置滿 24 小時重新起算。
    public static int NextCount(int failedCount, DateTimeOffset lastFailureAt, DateTimeOffset now) =>
        now - lastFailureAt >= IdleReset ? 1 : failedCount + 1;

    // IPv4 取完整位址（IPv4 對應的 IPv6 先轉回）；IPv6 以 /64 合併，一般用戶可任意更換後 64 位元。
    public static string IpKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }
}
