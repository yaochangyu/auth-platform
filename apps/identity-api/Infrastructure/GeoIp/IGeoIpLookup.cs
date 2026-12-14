using System.Net;

namespace IdentityApi.Infrastructure.GeoIp;

public record GeoLocation(string? CountryCode, string? City);

// 登入紀錄查地理位置的唯一接縫：正式用本機 GeoLite2，測試以固定結果取代。查不到一律回 null，不得拋例外。
public interface IGeoIpLookup
{
    GeoLocation? Lookup(IPAddress address);
}
