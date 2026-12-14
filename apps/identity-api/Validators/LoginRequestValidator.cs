using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    // 容器/本機環境沒有 TLS 終止（Auth:RequireHttps=false）時，回跳網址也是 http；正式環境維持只接受 https。
    private readonly bool _allowHttp;

    public LoginRequestValidator(IConfiguration configuration)
    {
        this._allowHttp = !configuration.GetValue("Auth:RequireHttps", true);

        this.RuleFor(request => request.Email)
            .NotEmpty().WithMessage("請輸入 Email 或手機號碼。")
            .Must(BeValidEmailOrPhone)
            .WithMessage("請輸入有效的 Email 或手機號碼（例如：0912345678）。");

        this.RuleFor(request => request.Password)
            .NotEmpty();

        this.RuleFor(request => request.ReturnUrl)
            .Must(this.BeAValidReturnUrl)
            .WithMessage("returnUrl 須為本地相對路徑或 .1111.com.tw 網域下的 https 網址（僅在 Auth:RequireHttps 為 false 的本機/容器環境才接受 http）。")
            .When(request => !string.IsNullOrEmpty(request.ReturnUrl));
    }

    private static readonly System.ComponentModel.DataAnnotations.EmailAddressAttribute EmailAttribute = new();

    private static bool BeValidEmailOrPhone(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return false;
        }

        if (identifier.Contains('@'))
        {
            return EmailAttribute.IsValid(identifier);
        }

        return System.Text.RegularExpressions.Regex.IsMatch(identifier, PhoneNumberValidatorRules.Pattern);
    }

    private bool BeAValidReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl))
        {
            return true;
        }

        if (returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        if (Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (this._allowHttp && uri.Scheme == Uri.UriSchemeHttp)))
        {
            if (this._allowHttp && uri.IsLoopback)
            {
                return true;
            }

            return uri.Host.Equals("1111.com.tw", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".1111.com.tw", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
