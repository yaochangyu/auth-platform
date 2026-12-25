namespace IdentityApi.Entities;

// 註冊冷卻以 Email 記錄（不論是否已註冊），否則可由冷卻與否探測帳號。只存小寫 Email 的雜湊；社群補填 Email 亦共用此表（key 加 "social-signup:" 前綴與註冊分開）。
public class RegistrationCooldown
{
    public required string EmailHash { get; set; }

    public DateTimeOffset RequestedAt { get; set; }
}
