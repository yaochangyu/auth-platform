namespace DemoHub.Infrastructure;

public sealed class DemoHubOptions
{
    public const string SectionName = "DemoHub";

    public string PublicBaseUrl { get; set; } = "http://127.0.0.1:8094";

    public string AuthPublicBaseUrl { get; set; } = "http://localhost:8091";

    public string AuthInternalBaseUrl { get; set; } = "http://identity-api:8091";

    public string MemberWebPublicBaseUrl { get; set; } = "http://localhost:8080";

    public string DeveloperWebPublicBaseUrl { get; set; } = "http://localhost:8092";

    public string AdminWebPublicBaseUrl { get; set; } = "http://localhost:8093";

    public string DeveloperApiBaseUrl { get; set; } = "http://developer-api:8080";

    public string MailpitBaseUrl { get; set; } = "http://mailpit:8025";

    public string SmspitBaseUrl { get; set; } = "http://smspit:8026";

    public string MailpitPublicUrl { get; set; } = "http://localhost:8025";

    public string SmspitPublicUrl { get; set; } = "http://localhost:8026";

    public string DevHubClientId { get; set; } = "demo-hub";

    public string? SeedShopSecret { get; set; }

    public string? SeedForumSecret { get; set; }
}
