using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class LogoutAllDevicesRequestValidator : AbstractValidator<LogoutAllDevicesRequest>
{
    public LogoutAllDevicesRequestValidator()
    {
        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
