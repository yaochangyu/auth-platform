namespace IdentityApi.Contracts;

public record UpdateMemberProfileRequest(
    string? DisplayName = null,
    DateOnly? Birthday = null,
    string? Education = null,
    string? Address = null,
    string? JobTitle = null);
