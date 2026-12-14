namespace IdentityApi.Entities;

// 一次性復原碼：只存雜湊，用過即作廢（UsedAt）。
public class RecoveryCode
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public required string CodeHash { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
