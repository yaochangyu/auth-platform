using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record LoginResponse(Guid MemberId, string Email, string DisplayName, MemberStatus Status, string? ReturnUrl, DateTimeOffset? PasswordExpiresAt = null);
