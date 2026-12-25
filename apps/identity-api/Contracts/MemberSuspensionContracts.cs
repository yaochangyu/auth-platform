namespace IdentityApi.Contracts;

public record MemberSuspensionRequest(Guid MemberId, string? CurrentPassword, string? Reason);

public record MemberReinstatementRequest(Guid MemberId, string? CurrentPassword, string? Reason = null);

public record SuspendedApplicationSummary(Guid Id, string Name, string ClientId);

public record MemberCircuitBreakerSummary(int RevokedApiKeys, long RevokedAuthorizations, long RevokedTokens);

public record MemberSuspensionResponse(
    AdministratorResponse Member,
    IReadOnlyList<SuspendedApplicationSummary> SuspendedApplications,
    MemberCircuitBreakerSummary CircuitBreaker,
    bool DirectorySynced = true);

public record MemberReinstatementResponse(
    AdministratorResponse Member,
    IReadOnlyList<SuspendedApplicationSummary> SuspendedApplications);
