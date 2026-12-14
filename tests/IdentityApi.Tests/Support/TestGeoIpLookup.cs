using System.Collections.Concurrent;
using System.Net;
using IdentityApi.Infrastructure.GeoIp;
using Microsoft.Extensions.Logging.Abstractions;

namespace IdentityApi.Tests.Support;

// 以固定結果取代 GeoLite2；也可切換成「資料庫檔案不存在」的真實查詢元件，驗證缺檔時回傳未知。
public class TestGeoIpLookup : IGeoIpLookup
{
    private readonly ConcurrentDictionary<string, GeoLocation> _results = new();
    private readonly MaxMindGeoIpLookup _missingDatabase = new("/nonexistent/GeoLite2-City.mmdb", NullLogger<MaxMindGeoIpLookup>.Instance);

    public bool UseMissingDatabase { get; set; }

    public void Set(string ip, string countryCode, string city) => this._results[ip] = new GeoLocation(countryCode, city);

    public GeoLocation? Lookup(IPAddress address) =>
        this.UseMissingDatabase
            ? this._missingDatabase.Lookup(address)
            : this._results.GetValueOrDefault(address.ToString());
}
