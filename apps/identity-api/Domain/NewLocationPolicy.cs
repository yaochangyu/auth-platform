namespace IdentityApi.Domain;

public record KnownLogin(string? CountryCode, string DeviceType, string OperatingSystem);

// 新位置判斷（ADR-0012）：基準為該會員近 90 天的成功登入（不含本次）。
// 沒有基準、本次地點未知都不通知；國家未曾出現、或裝置（類型＋作業系統，不含瀏覽器）未曾出現即為新位置。
// 本次裝置無法辨識時只以國家判斷；基準中的未知國家與未知裝置不放進「已出現」集合，但該筆仍算有基準。
public static class NewLocationPolicy
{
    public static bool IsNewLocation(IReadOnlyCollection<KnownLogin> baseline, string? countryCode, string deviceType, string operatingSystem)
    {
        if (baseline.Count == 0 || countryCode is null)
        {
            return false;
        }

        var countryIsNew = baseline.All(known => known.CountryCode != countryCode);
        var deviceIsKnowable = deviceType != "unknown" && operatingSystem != "unknown";
        var deviceIsNew = deviceIsKnowable
            && baseline.All(known => known.DeviceType != deviceType || known.OperatingSystem != operatingSystem);
        return countryIsNew || deviceIsNew;
    }
}
