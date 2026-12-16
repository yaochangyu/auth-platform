namespace IdentityApi.Entities;

// 社群登入拿不到可用 email 時的補填票證：驗證通過前不建立會員，所以狀態存在這裡。
// 票證字串是 Data Protection 保護過的 Id（無法偽造）；單次使用、15 分鐘過期。
public class SocialSignupTicket
{
    public Guid Id { get; set; }

    public required string Provider { get; set; }

    public required string Subject { get; set; }

    public string? Name { get; set; }

    public string? ReturnUrl { get; set; }

    // 綁定發起登入的瀏覽器：回呼時隨機產生 nonce 放進 HttpOnly Cookie，這裡只存雜湊；票證外洩也不能由別的瀏覽器使用。
    public required string NonceHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    // 補填的 Email 與寄出的驗證碼（只存雜湊，雜湊綁定票證與 Email，換信箱就驗不過）。
    public string? Email { get; set; }

    public string? CodeHash { get; set; }

    public DateTimeOffset? CodeSentAt { get; set; }

    public DateTimeOffset? CodeExpiresAt { get; set; }

    public int FailedAttempts { get; set; }
}
