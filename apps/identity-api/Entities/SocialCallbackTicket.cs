namespace IdentityApi.Entities;

// Apple form_post 跨站回呼轉換成同站 GET 完成端點的極短效單次票證（2 分鐘有效、單次原子核銷）。
public class SocialCallbackTicket
{
    public Guid Id { get; set; }

    public required string TokenHash { get; set; }

    public required string Provider { get; set; }

    public required string Subject { get; set; }

    public string? Email { get; set; }

    public bool EmailVerified { get; set; }

    public bool IsPrivateEmail { get; set; }

    public string? Name { get; set; }

    public string? ReturnUrl { get; set; }

    public Guid? LinkMemberId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ConsumedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
