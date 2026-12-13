using DeveloperApi.Contracts;
using FluentValidation;

namespace DeveloperApi.Validators;

internal static class ApplicationValidationRules
{
    // 只允許 http(s)，擋掉 javascript:、data: 等會在前端被當成連結或圖片來源執行的協定。
    internal static bool BeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

public class ApplicationRequestValidator : AbstractValidator<ApplicationRequest>
{
    public ApplicationRequestValidator()
    {
        this.RuleFor(request => request.Name).NotEmpty().MaximumLength(100);
        this.RuleFor(request => request.Description).NotEmpty().MaximumLength(500);
        this.RuleFor(request => request.ContactEmail).NotEmpty().EmailAddress().MaximumLength(254);
        this.RuleFor(request => request.LogoUrl)
            .Must(ApplicationValidationRules.BeHttpUrl).WithMessage("網址須為 http 或 https 的絕對網址。")
            .MaximumLength(2048)
            .When(request => !string.IsNullOrEmpty(request.LogoUrl));
        this.RuleFor(request => request.HomepageUrl)
            .Must(ApplicationValidationRules.BeHttpUrl).WithMessage("網址須為 http 或 https 的絕對網址。")
            .MaximumLength(2048)
            .When(request => !string.IsNullOrEmpty(request.HomepageUrl));
        this.RuleFor(request => request.Purpose)
            .NotEmpty().WithMessage("請填寫申請用途與業務說明。")
            .MaximumLength(1000);
        this.RuleFor(request => request.OrganizationName)
            .MaximumLength(100)
            .When(request => !string.IsNullOrEmpty(request.OrganizationName));
    }
}

public class CreateApplicationRequestValidator : AbstractValidator<CreateApplicationRequest>
{
    public CreateApplicationRequestValidator(IValidator<OAuthClientRequest> oauthClientValidator)
    {
        this.RuleFor(request => request.Name).NotEmpty().MaximumLength(100);
        this.RuleFor(request => request.Description).NotEmpty().MaximumLength(500);
        this.RuleFor(request => request.ContactEmail).NotEmpty().EmailAddress().MaximumLength(254);
        this.RuleFor(request => request.LogoUrl)
            .Must(ApplicationValidationRules.BeHttpUrl).WithMessage("網址須為 http 或 https 的絕對網址。")
            .MaximumLength(2048)
            .When(request => !string.IsNullOrEmpty(request.LogoUrl));
        this.RuleFor(request => request.HomepageUrl)
            .Must(ApplicationValidationRules.BeHttpUrl).WithMessage("網址須為 http 或 https 的絕對網址。")
            .MaximumLength(2048)
            .When(request => !string.IsNullOrEmpty(request.HomepageUrl));
        this.RuleFor(request => request.Purpose)
            .NotEmpty().WithMessage("請填寫申請用途與業務說明。")
            .MaximumLength(1000);
        this.RuleFor(request => request.OrganizationName)
            .MaximumLength(100)
            .When(request => !string.IsNullOrEmpty(request.OrganizationName));
        this.RuleFor(request => request.OAuthClient)
            .NotNull().WithMessage("請填寫 OAuth 2.1 客戶端設定。")
            .SetValidator(oauthClientValidator);
        this.RuleFor(request => request.OAuthClient.RedirectUris)
            .NotEmpty().WithMessage("請至少填寫一個 Redirect URI。")
            .When(request => request.OAuthClient is not null);
    }
}
