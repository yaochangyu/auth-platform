using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class TotpSetupRequestValidator : AbstractValidator<TotpSetupRequest>
{
    public TotpSetupRequestValidator() => this.RuleFor(request => request.CurrentPassword).NotEmpty();
}

public class TotpCodeRequestValidator : AbstractValidator<TotpCodeRequest>
{
    public TotpCodeRequestValidator() =>
        this.RuleFor(request => request.Code).NotEmpty().Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。");
}

public class TwoFactorLoginRequestValidator : AbstractValidator<TwoFactorLoginRequest>
{
    public TwoFactorLoginRequestValidator()
    {
        this.RuleFor(request => request.ChallengeToken).NotEmpty().MaximumLength(128);

        this.RuleFor(request => request)
            .Must(request => new[] { request.Code, request.RecoveryCode, request.EmailCode }.Count(value => !string.IsNullOrEmpty(value)) == 1)
            .WithName("secondFactor")
            .WithMessage("驗證碼、復原碼與 Email 驗證碼須擇一提供。");

        this.RuleFor(request => request.Code)
            .Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.Code));

        this.RuleFor(request => request.EmailCode)
            .Matches("^[0-9]{6}$").WithMessage("Email 驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.EmailCode));

        this.RuleFor(request => request.RecoveryCode)
            .MaximumLength(32)
            .Matches("^[0-9A-Za-z\\s-]+$").WithMessage("復原碼格式不正確。")
            .When(request => !string.IsNullOrEmpty(request.RecoveryCode));
    }
}

public class SecondFactorRequestValidator : AbstractValidator<SecondFactorRequest>
{
    public SecondFactorRequestValidator()
    {
        this.RuleFor(request => request.CurrentPassword).NotEmpty();

        this.RuleFor(request => request)
            .Must(request => new[] { request.Code, request.RecoveryCode, request.EmailCode }.Count(value => !string.IsNullOrEmpty(value)) == 1)
            .WithName("secondFactor")
            .WithMessage("驗證碼、復原碼與 Email 驗證碼須擇一提供。");

        this.RuleFor(request => request.Code)
            .Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.Code));

        this.RuleFor(request => request.EmailCode)
            .Matches("^[0-9]{6}$").WithMessage("Email 驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.EmailCode));

        this.RuleFor(request => request.RecoveryCode).MaximumLength(32);
    }
}

public class EmailOtpSendRequestValidator : AbstractValidator<EmailOtpSendRequest>
{
    public EmailOtpSendRequestValidator()
    {
        this.RuleFor(request => request.CurrentPassword).NotEmpty();
        this.RuleFor(request => request.Purpose).Must(purpose => purpose is "enable" or "verify").WithMessage("purpose 須為 enable 或 verify。");
    }
}

public class EmailOtpCodeRequestValidator : AbstractValidator<EmailOtpCodeRequest>
{
    public EmailOtpCodeRequestValidator() =>
        this.RuleFor(request => request.Code).NotEmpty().Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。");
}

public class EmailOtpLoginSendRequestValidator : AbstractValidator<EmailOtpLoginSendRequest>
{
    public EmailOtpLoginSendRequestValidator() => this.RuleFor(request => request.ChallengeToken).NotEmpty().MaximumLength(128);
}
