namespace IdentityApi.Entities;

public class RegistrationToken
{
    public Guid Id { get; set; }

    public required string Email { get; set; }

    public required string TokenHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
