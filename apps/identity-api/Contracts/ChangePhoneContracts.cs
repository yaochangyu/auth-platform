namespace IdentityApi.Contracts;

public record ChangePhoneRequest(string PhoneNumber, string Code, string CurrentPassword);

public record ChangePhoneResponse(string PhoneNumber, DateTimeOffset PhoneVerifiedAt, string Message);
