using System.Net;
using MaxMind.GeoIP2;

namespace IdentityApi.Infrastructure.GeoIp;

// 資料庫檔案（GeoLite2-City.mmdb）不進 Git，路徑由 GeoIp:DatabasePath 指定；缺檔或查詢失敗時回 null（地點顯示「未知」），登入不受影響。
public sealed class MaxMindGeoIpLookup : IGeoIpLookup, IDisposable
{
    private readonly DatabaseReader? _reader;

    public MaxMindGeoIpLookup(string? databasePath, ILogger<MaxMindGeoIpLookup> logger)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            logger.LogWarning("找不到 GeoIP 資料庫檔案，登入紀錄的地點將顯示為未知。請參考 docs/geoip-setup.md 設定 GeoIp:DatabasePath。");
            return;
        }

        try
        {
            this._reader = new DatabaseReader(databasePath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "GeoIP 資料庫檔案無法讀取，登入紀錄的地點將顯示為未知。");
        }
    }

    public GeoLocation? Lookup(IPAddress address)
    {
        try
        {
            return this._reader is not null && this._reader.TryCity(address, out var city) && city is not null
                ? new GeoLocation(city.Country.IsoCode, city.City.Name)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => this._reader?.Dispose();
}
