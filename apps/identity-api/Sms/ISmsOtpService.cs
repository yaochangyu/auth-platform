using IdentityApi.Entities;

namespace IdentityApi.Sms;

public record GenerateOtpResult(string Code, DateTimeOffset ExpiresAt);

public record VerifyOtpResult(bool Success, string? ErrorMessage, bool IsExpired = false, bool MaxAttemptsReached = false);

public interface ISmsOtpService
{
    Task<GenerateOtpResult> GenerateOtpAsync(string phoneNumber, SmsOtpPurpose purpose, CancellationToken cancellationToken = default, string? requestIp = null, Guid? requestMemberId = null);

    Task<VerifyOtpResult> VerifyOtpAsync(string phoneNumber, string code, SmsOtpPurpose purpose, CancellationToken cancellationToken = default);
}
