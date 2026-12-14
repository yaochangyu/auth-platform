namespace IdentityApi.Entities;

// ADR-0012：會員的 Authenticator（TOTP）。每位會員最多一筆；EnabledAt 為空代表只完成設定、尚未輸入驗證碼啟用。
public class TwoFactorCredential
{
    public Guid MemberId { get; set; }

    // 以 Data Protection 加密後的 Base32 密鑰，資料庫內不是明文。
    public required string ProtectedSecret { get; set; }

    public DateTimeOffset? EnabledAt { get; set; }

    // 最後一次成功使用的 30 秒時間區間編號；只接受更大的區間，防止同一組驗證碼重複使用。
    public long LastUsedTimeStep { get; set; }

    // 待啟用期間輸入錯誤驗證碼的次數；達上限即作廢待啟用的密鑰（不計入帳號鎖定）。
    public int FailedEnableAttempts { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
