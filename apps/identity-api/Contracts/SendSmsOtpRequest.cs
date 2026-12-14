using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record SendSmsOtpRequest(string PhoneNumber, SmsOtpPurpose Purpose = SmsOtpPurpose.PhoneVerification);
