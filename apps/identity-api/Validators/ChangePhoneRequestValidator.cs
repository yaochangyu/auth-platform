using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class ChangePhoneRequestValidator : AbstractValidator<ChangePhoneRequest>
{
    public ChangePhoneRequestValidator()
    {
        // 只收 09 開頭 10 碼：不收國際格式，避免同一支號碼以兩種寫法被不同會員綁定。
        this.RuleFor(request => request.PhoneNumber)
            .NotEmpty().WithMessage("手機號碼不可為空。")
            .Matches(@"^09\d{8}$").WithMessage("手機號碼格式無效，請輸入 09 開頭的 10 碼台灣手機號碼。");

        this.RuleFor(request => request.Code)
            .NotEmpty().WithMessage("驗證碼不可為空。")
            .Matches(@"^[0-9]{6}$").WithMessage("驗證碼必須為 6 碼數字。");

        this.RuleFor(request => request.CurrentPassword).NotEmpty();
    }
}
