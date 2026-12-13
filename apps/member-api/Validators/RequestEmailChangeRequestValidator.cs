using FluentValidation;
using MemberApi.Contracts;

namespace MemberApi.Validators;

public class RequestEmailChangeRequestValidator : AbstractValidator<RequestEmailChangeRequest>
{
    public RequestEmailChangeRequestValidator()
    {
        this.RuleFor(request => request.NewEmail)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254)
            .Must(email => email == email.Trim()).WithMessage("Email 前後不可有空白。");

        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
