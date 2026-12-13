using System.Text.Json;
using DemoHub.Infrastructure;

namespace DemoHub.Contracts;

public sealed record DemoSiteDto(
    Guid Id,
    string Slug,
    string Name,
    string Description,
    string AccentColor,
    string ClientId,
    bool HasSecret,
    Guid? DeveloperApplicationId,
    string RedirectUri,
    IReadOnlyList<string> DefaultScopes,
    bool IsSeeded,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateDemoSiteRequest(
    string Slug,
    string Name,
    string Description,
    string? AccentColor,
    string ClientId,
    string ClientSecret,
    IReadOnlyList<string>? DefaultScopes);

public sealed record UpdateDemoSiteRequest(
    string Name,
    string Description,
    string? AccentColor,
    string ClientId,
    string? ClientSecret,
    IReadOnlyList<string>? DefaultScopes);

public sealed record ProvisionDemoSiteRequest(
    string Slug,
    string Name,
    string Description,
    string Purpose,
    string? OrganizationName,
    string? AccentColor,
    IReadOnlyList<string>? DefaultScopes);

public sealed record DeveloperApplicationStatusDto(
    string Status,
    string? ReviewComment,
    DateTimeOffset? ReviewedAt);

public sealed record DemoHubConfigResponse(
    string PublicBaseUrl,
    string AuthPublicBaseUrl,
    string MemberWebPublicBaseUrl,
    string DeveloperWebPublicBaseUrl,
    string AdminWebPublicBaseUrl,
    string MailpitPublicUrl,
    string SmspitPublicUrl,
    string DevHubClientId,
    string DevHubRedirectUri,
    DeveloperLinkStatus Developer);

public sealed record DeveloperLinkStatus(
    bool Connected,
    string? Email,
    string? Nickname,
    string? Sub,
    DateTimeOffset? ExpiresAt);

public sealed record SiteSessionResponse(
    DemoSiteDto Site,
    bool Authenticated,
    string? LastError,
    SiteTokenSnapshot? Tokens,
    JsonElement? UserInfo,
    string? LastCodeVerifier,
    string? LastCodeChallenge,
    string? LastAuthorizeUrl,
    IReadOnlyList<OAuthTraceStep> Trace);

public sealed record SiteTokenSnapshot(
    string? TokenType,
    string? Scope,
    int? ExpiresIn,
    DateTimeOffset? ExpiresAt,
    bool HasRefreshToken,
    string? AccessTokenPreview,
    DecodedJwt? AccessTokenDecoded,
    DecodedJwt? IdTokenDecoded);
