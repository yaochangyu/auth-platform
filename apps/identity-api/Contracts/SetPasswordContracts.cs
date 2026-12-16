namespace IdentityApi.Contracts;

public record SetPasswordRequest(string Code, string NewPassword, string ConfirmPassword);
