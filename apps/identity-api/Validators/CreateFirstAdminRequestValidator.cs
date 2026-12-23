using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

// 密碼強度只套用在新帳號（見 FirstAdminSetupHandler）：既有會員是以現有密碼驗證身分。
public class CreateFirstAdminRequestValidator : AbstractValidator<CreateFirstAdminRequest>
{
    public CreateFirstAdminRequestValidator()
    {
        this.RuleFor(request => request.Token).NotEmpty();
        this.RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(254);
        this.RuleFor(request => request.Password).NotEmpty().MaximumLength(128);
        this.RuleFor(request => request.ConfirmPassword)
            .Equal(request => request.Password).WithMessage("確認密碼須與密碼一致。");
        this.RuleFor(request => request.DisplayName).NotEmpty().MaximumLength(50);
    }
}
