using AuthShared;
using DeveloperApi.Entities;

namespace DeveloperApi.Contracts;

public record ApplicationResponse(
    Guid Id,
    string ClientId,
    string Name,
    string Description,
    string ContactEmail,
    string? LogoUrl,
    string? HomepageUrl,
    string Purpose,
    string? OrganizationName,
    string? ReviewComment,
    DateTimeOffset? ReviewedAt,
    ApplicationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static ApplicationResponse From(DeveloperApplication application) => new(
        application.Id,
        application.ClientId,
        application.Name,
        application.Description,
        application.ContactEmail,
        application.LogoUrl,
        application.HomepageUrl,
        application.Purpose,
        application.OrganizationName,
        application.ReviewComment,
        application.ReviewedAt,
        application.Status,
        application.CreatedAt,
        application.UpdatedAt);
}

public record ApplicationListResponse(IReadOnlyList<ApplicationResponse> Items);
