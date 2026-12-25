using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record CreateEmployeeRequest(
    string Email,
    string DisplayName,
    string CurrentPassword,
    Guid? ReleaseUnverifiedMemberId = null);

public record CreateEmployeeResponse(
    AdministratorResponse Member,
    string TemporaryPassword);

public record EmailInUseOccupier(
    Guid MemberId,
    MemberStatus Status,
    string Role,
    bool EmailVerified);
