using AuthShared;

namespace AdminApi.Entities;

// developer-api 擁有的 developer_applications 表（由它的 migration 建立），admin-api 只讀取並更新審核狀態。
public class ManagedApplication
{
    public Guid Id { get; set; }

    public Guid OwnerMemberId { get; set; }

    public required string ClientId { get; set; }

    public required string Name { get; set; }

    public required string Description { get; set; }

    public required string ContactEmail { get; set; }

    public string? LogoUrl { get; set; }

    public string? HomepageUrl { get; set; }

    public string Purpose { get; set; } = string.Empty;

    public string? OrganizationName { get; set; }

    public string? ReviewComment { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }

    public ApplicationStatus Status { get; set; }

    public FieldChangeStatus FieldChangeStatus { get; set; }

    public string? FieldChangeReviewComment { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

// developer-api 擁有的 developer_application_field_consents 表。
public class ManagedApplicationFieldConsent
{
    public Guid Id { get; set; }

    public Guid ApplicationId { get; set; }

    public required string Stage { get; set; }

    public required string Field { get; set; }

    public bool Required { get; set; }

    public required string Purpose { get; set; }

    public DateTimeOffset? AddedAt { get; set; }
}

// developer-api 擁有的 developer_api_keys 表；斷路時把該專案所有金鑰標為已撤銷。
public class ManagedApiKey
{
    public Guid Id { get; set; }

    public Guid ApplicationId { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
