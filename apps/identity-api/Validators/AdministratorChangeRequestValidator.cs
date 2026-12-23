using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class AdministratorChangeRequestValidator : AbstractValidator<AdministratorChangeRequest>
{
    public AdministratorChangeRequestValidator()
    {
        this.RuleFor(request => request.MemberId).NotEmpty();
        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
