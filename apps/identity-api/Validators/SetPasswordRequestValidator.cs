using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class SetPasswordRequestValidator : AbstractValidator<SetPasswordRequest>
{
    public SetPasswordRequestValidator()
    {
        this.RuleFor(request => request.Code)
            .NotEmpty().WithMessage("驗證碼不可為空。")
            .Matches(@"^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。");

        this.RuleFor(request => request.NewPassword)
            .MustBeStrongPassword();

        this.RuleFor(request => request.ConfirmPassword)
            .Equal(request => request.NewPassword).WithMessage("確認密碼須與新密碼一致。");
    }
}
