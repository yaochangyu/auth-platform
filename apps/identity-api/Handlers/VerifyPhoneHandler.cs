using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Sms;

namespace IdentityApi.Handlers;

public enum VerifyPhoneOutcome
{
    Success,
    InvalidCode,
    Expired,
    MaxAttemptsReached,
}

public record VerifyPhoneResult(
    VerifyPhoneOutcome Outcome,
    string? Message = null,
    DateTimeOffset? VerifiedAt = null);

public class VerifyPhoneHandler(ISmsOtpService smsOtpService, TimeProvider timeProvider)
{
    public async Task<VerifyPhoneResult> HandleAsync(VerifyPhoneRequest request, CancellationToken cancellationToken)
    {
        var verifyOtpResult = await smsOtpService.VerifyOtpAsync(
            request.PhoneNumber,
            request.Code,
            SmsOtpPurpose.PhoneVerification,
            cancellationToken);

        if (!verifyOtpResult.Success)
        {
            if (verifyOtpResult.IsExpired)
            {
                return new VerifyPhoneResult(VerifyPhoneOutcome.Expired, verifyOtpResult.ErrorMessage);
            }

            if (verifyOtpResult.MaxAttemptsReached)
            {
                return new VerifyPhoneResult(VerifyPhoneOutcome.MaxAttemptsReached, verifyOtpResult.ErrorMessage);
            }

            return new VerifyPhoneResult(VerifyPhoneOutcome.InvalidCode, verifyOtpResult.ErrorMessage);
        }

        // 只校驗驗證碼；綁定或變更會員手機改走 PUT /api/v1/member/phone（須重新輸入密碼）。
        return new VerifyPhoneResult(VerifyPhoneOutcome.Success, "手機號碼驗證成功。", timeProvider.GetUtcNow());
    }
}
