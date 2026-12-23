namespace IdentityApi.Entities;

// 帳號＋來源 IP 的退避狀態。
public class LoginBackoff
{
    public required string AccountKey { get; set; }

    public required string Ip { get; set; }

    public int FailedCount { get; set; }

    public DateTimeOffset LastFailureAt { get; set; }

    public DateTimeOffset RetryAt { get; set; }
}
