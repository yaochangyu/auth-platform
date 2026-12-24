using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class ExpiredPasswordRequestValidator : AbstractValidator<ExpiredPasswordRequest>
{
    public ExpiredPasswordRequestValidator()
    {
        this.RuleFor(request => request.ChangeToken)
            .NotEmpty();

        this.RuleFor(request => request.NewPassword)
            .MustBeStrongPassword();

        this.RuleFor(request => request.ConfirmPassword)
            .Equal(request => request.NewPassword).WithMessage("確認密碼須與新密碼一致。");
    }
}
