namespace IdentityApi.Entities;

public class MemberFieldConsent
{
    public Guid Id { get; set; }

    public required string AuthorizationId { get; set; }

    public Guid MemberId { get; set; }

    public required string ClientId { get; set; }

    public required string Field { get; set; }

    public bool Required { get; set; }

    public required string Purpose { get; set; }

    public DateTimeOffset ConsentedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
