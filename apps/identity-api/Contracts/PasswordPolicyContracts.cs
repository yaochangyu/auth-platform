namespace IdentityApi.Contracts;

public record ExpiredPasswordRequest(string ChangeToken, string NewPassword, string ConfirmPassword);

public record PasswordStatusResponse(bool HasPassword, DateTimeOffset? ExpiresAt, bool ExpiringSoon, bool Expired, bool ChangeRequired);
