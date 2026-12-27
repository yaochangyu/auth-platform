using System.Text.Json;
using System.Text.Json.Serialization;
using AdminApi.Entities;
using AuthShared;

namespace AdminApi.Contracts;

public enum OAuthClientType
{
    Public,
    Confidential,
}

public record FieldConsentItem(string Field, bool Required, string Purpose);

public enum FieldChangeDecision
{
    Approve,
    Reject,
}

public record FieldChangeReviewRequest(
    [property: JsonRequired] FieldChangeDecision Decision,
    string? Reason,
    string? ReviewVersion = null);

public record AdminApplicationResponse(
    Guid Id,
    Guid OwnerMemberId,
    string OwnerStatus,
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
    OAuthClientType? ClientType,
    IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string> PostLogoutRedirectUris,
    IReadOnlyList<string> Scopes,
    ApplicationStatus Status,
    IReadOnlyList<FieldConsentItem> ApprovedFieldConsents,
    IReadOnlyList<FieldConsentItem> PendingFieldConsents,
    FieldChangeStatus FieldChangeStatus,
    string? FieldChangeReviewComment,
    string ReviewVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static AdminApplicationResponse From(
        ManagedApplication application,
        string ownerStatus = "Active",
        OAuthClientType? clientType = null,
        IReadOnlyList<string>? redirectUris = null,
        IReadOnlyList<string>? postLogoutRedirectUris = null,
        IReadOnlyList<string>? scopes = null,
        IReadOnlyList<ManagedApplicationFieldConsent>? fieldConsents = null,
        string reviewVersion = "") => new(
        application.Id,
        application.OwnerMemberId,
        ownerStatus,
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
        clientType,
        redirectUris ?? [],
        postLogoutRedirectUris ?? [],
        scopes ?? [],
        application.Status,
        fieldConsents?.Where(c => c.Stage == MemberConsentFields.StageApproved)
            .Select(c => new FieldConsentItem(c.Field, c.Required, c.Purpose)).ToList() ?? [],
        fieldConsents?.Where(c => c.Stage == MemberConsentFields.StagePending)
            .Select(c => new FieldConsentItem(c.Field, c.Required, c.Purpose)).ToList() ?? [],
        application.FieldChangeStatus,
        application.FieldChangeReviewComment,
        reviewVersion,
        application.CreatedAt,
        application.UpdatedAt);
}

public record AdminApplicationListResponse(IReadOnlyList<AdminApplicationResponse> Items, int Total, int Page, int PageSize);

public record StatusChangeRequest(
    [property: JsonRequired] ApplicationStatus Status,
    string? Reason,
    string? ReviewVersion = null);

// 斷路連帶作廢的數量，同時寫進稽核紀錄的補充資訊。
public record CircuitBreakerResult(int RevokedApiKeys, long RevokedAuthorizations, long RevokedTokens);

public record StatusChangeResponse(AdminApplicationResponse Application, CircuitBreakerResult? CircuitBreaker);

public record AuditLogResponse(
    long Id,
    DateTimeOffset OccurredAt,
    Guid ActorMemberId,
    string? ActorEmail,
    string? ActorAuthSource,
    string ClientIp,
    string Action,
    string TargetType,
    string TargetId,
    string? TargetEmail,
    string? TargetAuthSource,
    JsonElement? Before,
    JsonElement? After,
    JsonElement? Details)
{
    public static AuditLogResponse From(
        AuditLog log,
        (string Email, string AuthSource)? actor = null,
        (string Email, string AuthSource)? target = null) => new(
        log.Id,
        log.OccurredAt,
        log.ActorMemberId,
        actor?.Email,
        actor?.AuthSource,
        log.ClientIp,
        log.Action,
        log.TargetType,
        log.TargetId,
        target?.Email,
        target?.AuthSource,
        Parse(log.BeforeJson),
        Parse(log.AfterJson),
        Parse(log.DetailsJson));

    private static JsonElement? Parse(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
}

public record AuditLogListResponse(IReadOnlyList<AuditLogResponse> Items, int Total, int Page, int PageSize);

public record FailedEmailResponse(
    Guid Id,
    string ToEmail,
    string Subject,
    string Status,
    int AttemptCount,
    int MaxRetries,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt);

public record FailedEmailListResponse(IReadOnlyList<FailedEmailResponse> Items, int Total, int Page, int PageSize);
