namespace IdentityApi.Contracts;

public record SetupStatusResponse(bool Required);

public record CreateFirstAdminRequest(string Token, string Email, string Password, string ConfirmPassword, string DisplayName);

public record CreateFirstAdminResponse(Guid MemberId, string Email, bool Promoted);
