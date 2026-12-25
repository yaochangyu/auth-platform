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

public record ResetEmployeePasswordRequest(
    Guid MemberId,
    string CurrentPassword);

public record ResetEmployeePasswordResponse(
    AdministratorResponse Member,
    string TemporaryPassword);

public record ChangeEmployeeEmailRequest(
    Guid MemberId,
    string NewEmail,
    string CurrentPassword,
    Guid? ReleaseUnverifiedMemberId = null);

public record ChangeEmployeeEmailResponse(
    AdministratorResponse Member,
    bool DirectorySynced);
