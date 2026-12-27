namespace DeveloperApi.Contracts;

public record FieldConsentItem(string Field, bool Required, string Purpose);

public record FieldConsentsUpdateRequest(IReadOnlyList<FieldConsentItem> FieldConsents);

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
    OAuthClientRequest OAuthClient,
    IReadOnlyList<FieldConsentItem>? FieldConsents = null);
