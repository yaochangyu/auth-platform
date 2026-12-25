using FluentValidation;
using IdentityApi.Contracts;

namespace IdentityApi.Validators;

public class MemberSuspensionRequestValidator : AbstractValidator<MemberSuspensionRequest>
{
    public MemberSuspensionRequestValidator()
    {
        this.RuleFor(request => request.MemberId).NotEmpty().WithMessage("請指定會員識別碼。");
        this.RuleFor(request => request.CurrentPassword).NotEmpty().WithMessage("請輸入目前密碼。");
        this.RuleFor(request => request.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason)).WithMessage("請填寫停權原因。")
            .MaximumLength(500).WithMessage("停權原因不可超過 500 字。");
    }
}

public class MemberReinstatementRequestValidator : AbstractValidator<MemberReinstatementRequest>
{
    public MemberReinstatementRequestValidator()
    {
        this.RuleFor(request => request.MemberId).NotEmpty().WithMessage("請指定會員識別碼。");
        this.RuleFor(request => request.CurrentPassword).NotEmpty().WithMessage("請輸入目前密碼。");
        this.RuleFor(request => request.Reason)
            .MaximumLength(500).WithMessage("復權原因不可超過 500 字。")
            .When(request => request.Reason is not null);
    }
}
