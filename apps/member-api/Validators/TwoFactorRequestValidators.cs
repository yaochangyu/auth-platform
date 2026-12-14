using FluentValidation;
using MemberApi.Contracts;

namespace MemberApi.Validators;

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
            .Must(request => string.IsNullOrEmpty(request.Code) != string.IsNullOrEmpty(request.RecoveryCode))
            .WithName("secondFactor")
            .WithMessage("驗證碼與復原碼須擇一提供。");

        this.RuleFor(request => request.Code)
            .Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.Code));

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
            .Must(request => string.IsNullOrEmpty(request.Code) != string.IsNullOrEmpty(request.RecoveryCode))
            .WithName("secondFactor")
            .WithMessage("驗證碼與復原碼須擇一提供。");

        this.RuleFor(request => request.Code)
            .Matches("^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。")
            .When(request => !string.IsNullOrEmpty(request.Code));

        this.RuleFor(request => request.RecoveryCode).MaximumLength(32);
    }
}
