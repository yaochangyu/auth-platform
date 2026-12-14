namespace IdentityApi.Contracts;

public record VerifyPhoneRequest(string PhoneNumber, string Code);
