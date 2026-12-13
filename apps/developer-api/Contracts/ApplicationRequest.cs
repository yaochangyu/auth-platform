namespace DeveloperApi.Contracts;

public record ApplicationRequest(
    string Name,
    string Description,
    string ContactEmail,
    string? LogoUrl,
    string? HomepageUrl,
    string Purpose,
    string? OrganizationName);

public record CreateApplicationRequest(
    string Name,
    string Description,
    string ContactEmail,
    string? LogoUrl,
    string? HomepageUrl,
    string Purpose,
    string? OrganizationName,
    OAuthClientRequest OAuthClient);
