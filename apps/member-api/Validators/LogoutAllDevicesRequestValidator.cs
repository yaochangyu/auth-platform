using FluentValidation;
using MemberApi.Contracts;

namespace MemberApi.Validators;

public class LogoutAllDevicesRequestValidator : AbstractValidator<LogoutAllDevicesRequest>
{
    public LogoutAllDevicesRequestValidator()
    {
        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
