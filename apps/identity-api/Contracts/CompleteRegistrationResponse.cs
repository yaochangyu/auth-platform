using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record CompleteRegistrationResponse(Guid MemberId, string Email, MemberStatus Status, string Message);
