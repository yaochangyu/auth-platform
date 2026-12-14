namespace IdentityApi.Entities;

// 寄到會員 Email 的 6 碼驗證碼。每位會員只有一筆（新碼直接取代舊碼＝作廢舊碼），只存雜湊。
public class EmailOtp
{
    public Guid MemberId { get; set; }

    public required string CodeHash { get; set; }

    public DateTimeOffset SentAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    // 綁定時輸入錯誤的次數；達上限即作廢該碼（不計入帳號鎖定）。
    public int FailedAttempts { get; set; }
}
