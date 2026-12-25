using FluentValidation;
using IdentityApi.Contracts;
using IdentityApi.Domain;

namespace IdentityApi.Validators;

public class CreateEmployeeRequestValidator : AbstractValidator<CreateEmployeeRequest>
{
    public CreateEmployeeRequestValidator()
    {
        this.RuleFor(request => request.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254)
            .Must(email => email == email.Trim()).WithMessage("Email 前後不可有空白。")
            .Must(email => !ReservedEmailDomains.IsVoidInvalid(email)).WithMessage("此 Email 網域不可使用。");

        this.RuleFor(request => request.DisplayName)
            .NotEmpty()
            .MaximumLength(50);

        this.RuleFor(request => request.CurrentPassword)
            .NotEmpty();
    }
}
