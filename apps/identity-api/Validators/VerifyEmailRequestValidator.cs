using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class VerifyEmailRequestValidator : AbstractValidator<VerifyEmailRequest>
{
    public VerifyEmailRequestValidator()
    {
        this.RuleFor(request => request.VerificationToken)
            .NotEmpty();
    }
}
