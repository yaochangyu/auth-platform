using FluentValidation;

namespace IdentityApi.Validators;

public static class PasswordRuleExtensions
{
    public static IRuleBuilderOptions<T, string> MustBeStrongPassword<T>(this IRuleBuilder<T, string> ruleBuilder)
    {
        return ruleBuilder
            .NotEmpty()
            .Length(8, 128)
            .Matches("[A-Z]").WithMessage("密碼須包含至少一個大寫字母。")
            .Matches("[a-z]").WithMessage("密碼須包含至少一個小寫字母。")
            .Matches("[0-9]").WithMessage("密碼須包含至少一個數字。")
            .Matches(@"[!-/:-@\[-`{-~]").WithMessage("密碼須包含至少一個半形標點符號（如 ! @ # $）。");
    }
}
