namespace DeveloperApi.Entities;

public class DeveloperApplicationFieldConsent
{
    public Guid Id { get; set; }

    public Guid ApplicationId { get; set; }

    public required string Stage { get; set; }

    public required string Field { get; set; }

    public bool Required { get; set; }

    public required string Purpose { get; set; }

    public DateTimeOffset? AddedAt { get; set; }
}
