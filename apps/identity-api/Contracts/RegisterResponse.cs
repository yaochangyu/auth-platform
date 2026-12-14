using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record RegisterResponse(Guid MemberId, string Email, MemberStatus Status, string Message);
