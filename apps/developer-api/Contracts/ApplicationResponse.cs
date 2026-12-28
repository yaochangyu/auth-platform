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
    IReadOnlyList<FieldConsentItem> ApprovedFieldConsents,
    IReadOnlyList<FieldConsentItem> PendingFieldConsents,
    FieldChangeStatus FieldChangeStatus,
    string? FieldChangeReviewComment,
    int ActiveMemberCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static ApplicationResponse From(
        DeveloperApplication application,
        IReadOnlyList<DeveloperApplicationFieldConsent>? consents = null,
        int activeMemberCount = 0)
    {
        var approved = consents?
            .Where(c => c.Stage == MemberConsentFields.StageApproved)
            .Select(c => new FieldConsentItem(c.Field, c.Required, c.Purpose))
            .ToList() ?? [];
        var pending = consents?
            .Where(c => c.Stage == MemberConsentFields.StagePending)
            .Select(c => new FieldConsentItem(c.Field, c.Required, c.Purpose))
            .ToList() ?? [];

        return new(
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
            approved,
            pending,
            application.FieldChangeStatus,
            application.FieldChangeReviewComment,
            activeMemberCount,
            application.CreatedAt,
            application.UpdatedAt);
    }
}

public record ApplicationListResponse(IReadOnlyList<ApplicationResponse> Items);
