using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class RequestEmailChangeRequestValidator : AbstractValidator<RequestEmailChangeRequest>
{
    public RequestEmailChangeRequestValidator()
    {
        this.RuleFor(request => request.NewEmail)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254)
            .Must(email => email == email.Trim()).WithMessage("Email 前後不可有空白。")
            .Must(email => !IdentityApi.Domain.ReservedEmailDomains.IsVoidInvalid(email))
            .WithMessage("此 Email 網域不可使用。");

        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
