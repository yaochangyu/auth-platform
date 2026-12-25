namespace IdentityApi.Contracts;

public record CompleteRegistrationRequest(
    string VerificationToken,
    string Password,
    string ConfirmPassword,
    string DisplayName,
    string? PhoneNumber = null);
