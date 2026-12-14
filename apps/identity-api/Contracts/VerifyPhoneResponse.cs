namespace IdentityApi.Contracts;

public record VerifyPhoneResponse(bool Success, string Message, string PhoneNumber, DateTimeOffset? VerifiedAt = null);
