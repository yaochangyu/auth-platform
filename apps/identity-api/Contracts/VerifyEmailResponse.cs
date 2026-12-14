using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record VerifyEmailResponse(Guid MemberId, string Email, MemberStatus Status, string Message);
