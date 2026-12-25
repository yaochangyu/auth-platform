using FluentValidation;
using IdentityApi.Contracts;
using MimeKit;

namespace IdentityApi.Validators;

public class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        this.RuleFor(request => request.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254)
            .Must(email => !string.IsNullOrEmpty(email)
                && MailboxAddress.TryParse(email, out var parsed)
                && string.Equals(parsed.Address, email, StringComparison.Ordinal))
            .WithMessage("Email 格式無效")
            .Must(email => !IdentityApi.Domain.ReservedEmailDomains.IsVoidInvalid(email))
            .WithMessage("此 Email 網域不可使用。");
    }
}
