namespace IdentityApi.Entities;

// 帳號層級的累計（跨 IP）。AccountKey 為 "m:{會員 Id}" 或 "u:{不存在帳號的識別字串雜湊}"。
public class LoginThrottle
{
    public required string AccountKey { get; set; }

    public int FailedCount { get; set; }

    public DateTimeOffset? DisabledAt { get; set; }

    public int SecondFactorFailures { get; set; }

    public DateTimeOffset LastFailureAt { get; set; }
}
