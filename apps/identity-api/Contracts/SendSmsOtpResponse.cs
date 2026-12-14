namespace IdentityApi.Contracts;

public record SendSmsOtpResponse(string Message, int RetryAfterSeconds);
