namespace IdentityApi.Contracts;

public record LoginAttemptDto(
    DateTimeOffset OccurredAt,
    bool Succeeded,
    string? FailureReason,
    string Method,
    string IpAddress,
    string? CountryCode,
    string? City,
    string DeviceType,
    string OperatingSystem,
    string Browser);

public record LoginAttemptListResponse(IReadOnlyList<LoginAttemptDto> Items);
