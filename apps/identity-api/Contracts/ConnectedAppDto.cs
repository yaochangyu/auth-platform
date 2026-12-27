namespace IdentityApi.Contracts;

public record ConsentedAppField(string Field, string Label, bool Required, string Purpose);

public record ConnectedAppDto(
    Guid AppId,
    string AppName,
    string AppIdentifier,
    string? LogoUrl,
    string[] Scopes,
    DateTimeOffset AuthorizedAt,
    DateTimeOffset? LastUsedAt,
    IReadOnlyList<ConsentedAppField> ConsentedFields);
