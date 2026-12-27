using AuthShared;
using DeveloperApi.Contracts;
using FluentValidation;

namespace DeveloperApi.Validators;

internal static class ApplicationValidationRules
{
    // 只允許 http(s)，擋掉 javascript:、data: 等會在前端被當成連結或圖片來源執行的協定。
    internal static bool BeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    internal static bool BeValidFieldConsentList(IReadOnlyList<FieldConsentItem>? items) =>
        items is null ||
        (items.All(i => i is not null) &&
         items.Select(i => i.Field).Distinct(StringComparer.Ordinal).Count() == items.Count);
}

public class FieldConsentItemValidator : AbstractValidator<FieldConsentItem>
{
    public FieldConsentItemValidator()
    {
        this.RuleFor(x => x.Field)
            .Must(f => MemberConsentFields.All.Contains(f, StringComparer.Ordinal))
            .WithMessage("不支援的會員資料欄位代碼。");
        this.RuleFor(x => x.Purpose)
            .Must(p => !string.IsNullOrWhiteSpace(p))
            .WithMessage("請填寫欄位使用目的。")
            .MaximumLength(200);
    }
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
        this.RuleFor(request => request.FieldConsents)
            .Must(ApplicationValidationRules.BeValidFieldConsentList)
            .WithMessage("會員資料欄位不可重複申請。")
            .When(request => request.FieldConsents is not null);
        this.RuleForEach(request => request.FieldConsents!)
            .NotNull().WithMessage("欄位授權項目不可為 null。")
            .SetValidator(new FieldConsentItemValidator())
            .When(request => request.FieldConsents is not null);
    }
}

public class FieldConsentsUpdateRequestValidator : AbstractValidator<FieldConsentsUpdateRequest>
{
    public FieldConsentsUpdateRequestValidator()
    {
        this.RuleFor(request => request.FieldConsents)
            .NotNull()
            .Must(ApplicationValidationRules.BeValidFieldConsentList)
            .WithMessage("會員資料欄位不可重複申請。");
        this.RuleForEach(request => request.FieldConsents!)
            .NotNull().WithMessage("欄位授權項目不可為 null。")
            .SetValidator(new FieldConsentItemValidator())
            .When(request => request.FieldConsents is not null);
    }
}
