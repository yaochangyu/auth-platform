namespace IdentityApi.Entities;

public enum SmsOtpPurpose
{
    PhoneVerification = 1,
    Login = 2,
    PasswordReset = 3,
}

public class SmsOtp
{
    public const int MaxAttemptsAllowed = 5;

    public Guid Id { get; set; }

    public required string PhoneNumber { get; set; }

    public required string CodeHash { get; set; }

    public SmsOtpPurpose Purpose { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? ConsumedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // 發送請求的來源 IP（防簡訊轟炸的每 IP 每日額度用）。
    public string? RequestIp { get; set; }

    // 發送當下已登入的會員（每會員每日額度用）；匿名呼叫為 null。
    public Guid? RequestMemberId { get; set; }

    public bool IsExpired(DateTimeOffset now) => now > ExpiresAt;

    public bool HasReachedMaxAttempts() => Attempts >= MaxAttemptsAllowed;

    public void IncrementAttempts()
    {
        Attempts++;
    }

    public void Consume(DateTimeOffset now)
    {
        ConsumedAt = now;
    }
}
