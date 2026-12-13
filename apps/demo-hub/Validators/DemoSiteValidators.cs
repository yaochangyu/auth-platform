using FluentValidation;
using DemoHub.Contracts;

namespace DemoHub.Validators;

public static class DemoScopeRules
{
    public static readonly string[] AllowedScopes = ["openid", "profile", "email", "offline_access"];

    public static IReadOnlyList<string> Normalize(IReadOnlyList<string>? scopes)
    {
        if (scopes is null || scopes.Count == 0)
        {
            return ["openid", "profile", "email", "offline_access"];
        }

        var normalized = scopes
            .Where(scope => !string.IsNullOrWhiteSpace(scope))
            .Select(scope => scope.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (!normalized.Contains("openid", StringComparer.Ordinal))
        {
            normalized.Insert(0, "openid");
        }

        return normalized;
    }

    public static bool AreValid(IReadOnlyList<string>? scopes) =>
        scopes is null || scopes.All(scope => AllowedScopes.Contains(scope, StringComparer.Ordinal));
}

public sealed class CreateDemoSiteValidator : AbstractValidator<CreateDemoSiteRequest>
{
    public CreateDemoSiteValidator()
    {
        this.RuleFor(request => request.Slug)
            .NotEmpty().WithMessage("請輸入站台識別代碼（slug）。")
            .Matches("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")
            .WithMessage("slug 僅能使用小寫英文字母、數字與連字號（長度 3–40，且開頭結尾不能為連字號）。");

        this.RuleFor(request => request.Name)
            .NotEmpty().WithMessage("請輸入站台名稱。")
            .MaximumLength(60);

        this.RuleFor(request => request.Description)
            .MaximumLength(300);

        this.RuleFor(request => request.ClientId)
            .NotEmpty().WithMessage("請輸入 Client ID。");

        this.RuleFor(request => request.ClientSecret)
            .NotEmpty().WithMessage("請輸入 Client Secret。");

        this.RuleFor(request => request.DefaultScopes)
            .Must(DemoScopeRules.AreValid)
            .WithMessage($"只能選擇這些範疇：{string.Join("、", DemoScopeRules.AllowedScopes)}。");
    }
}

public sealed class UpdateDemoSiteValidator : AbstractValidator<UpdateDemoSiteRequest>
{
    public UpdateDemoSiteValidator()
    {
        this.RuleFor(request => request.Name)
            .NotEmpty().WithMessage("請輸入站台名稱。")
            .MaximumLength(60);

        this.RuleFor(request => request.Description)
            .MaximumLength(300);

        this.RuleFor(request => request.ClientId)
            .NotEmpty().WithMessage("請輸入 Client ID。");

        this.RuleFor(request => request.DefaultScopes)
            .Must(DemoScopeRules.AreValid)
            .WithMessage($"只能選擇這些範疇：{string.Join("、", DemoScopeRules.AllowedScopes)}。");
    }
}

public sealed class ProvisionDemoSiteValidator : AbstractValidator<ProvisionDemoSiteRequest>
{
    public ProvisionDemoSiteValidator()
    {
        this.RuleFor(request => request.Slug)
            .NotEmpty().WithMessage("請輸入站台識別代碼（slug）。")
            .Matches("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")
            .WithMessage("slug 僅能使用小寫英文字母、數字與連字號（長度 3–40，且開頭結尾不能為連字號）。");

        this.RuleFor(request => request.Name)
            .NotEmpty().WithMessage("請輸入站台名稱。")
            .MaximumLength(60);

        this.RuleFor(request => request.Description)
            .MaximumLength(300);

        this.RuleFor(request => request.Purpose)
            .NotEmpty().WithMessage("請填寫申請用途／業務說明。")
            .MaximumLength(1000);

        this.RuleFor(request => request.OrganizationName)
            .MaximumLength(100)
            .When(request => !string.IsNullOrEmpty(request.OrganizationName));

        this.RuleFor(request => request.DefaultScopes)
            .Must(DemoScopeRules.AreValid)
            .WithMessage($"只能選擇這些範疇：{string.Join("、", DemoScopeRules.AllowedScopes)}。");
    }
}
