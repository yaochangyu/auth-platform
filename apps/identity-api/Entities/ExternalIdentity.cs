namespace IdentityApi.Entities;

// 社群登入的外部身分：會員在某個提供者（google、microsoft…）上的使用者代號（sub）。
// （Provider, Subject）全站唯一；不儲存提供者的 Token，只靠它辨認「同一個人」。
public class ExternalIdentity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public required string Provider { get; set; }

    public required string Subject { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }

    // 會員解除綁定的時間。解除採軟刪除（全域查詢過濾掉），保留（Provider, Subject）的紀錄：
    // 同一個社群帳號之後再登入只會得到 link-required，不會被自動綁回去或建立成新會員。
    public DateTimeOffset? UnlinkedAt { get; set; }
}
