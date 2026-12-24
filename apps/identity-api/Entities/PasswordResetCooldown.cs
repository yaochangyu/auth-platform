namespace IdentityApi.Entities;

// 忘記密碼的冷卻以 Email 記錄（不論是否已註冊），否則可由冷卻與否探測帳號。只存小寫 Email 的雜湊。
public class PasswordResetCooldown
{
    public required string EmailHash { get; set; }

    public DateTimeOffset RequestedAt { get; set; }
}
