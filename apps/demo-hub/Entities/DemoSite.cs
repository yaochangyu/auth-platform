namespace DemoHub.Entities;

public class DemoSite
{
    public Guid Id { get; set; }

    public required string Slug { get; set; }

    public required string Name { get; set; }

    public string Description { get; set; } = string.Empty;

    public string AccentColor { get; set; } = "#0f766e";

    public required string ClientId { get; set; }

    public required string ProtectedClientSecret { get; set; }

    public Guid? DeveloperApplicationId { get; set; }

    public string DefaultScopes { get; set; } = "openid profile email offline_access";

    public bool IsSeeded { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
