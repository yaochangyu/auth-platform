using AdminApi.Contracts;
using AuthShared;
using FluentValidation;

namespace AdminApi.Validators;

public class StatusChangeRequestValidator : AbstractValidator<StatusChangeRequest>
{
    public StatusChangeRequestValidator()
    {
        // PendingReview 是新專案與重送的初始審核狀態，管理員不可手動設回。
        this.RuleFor(request => request.Status)
            .Must(status => status is ApplicationStatus.Active or ApplicationStatus.Suspended or ApplicationStatus.Rejected)
            .WithMessage("狀態只能設為 Active、Suspended 或 Rejected。");
        this.RuleFor(request => request.Reason).MaximumLength(500);
        this.RuleFor(request => request.Reason)
            .NotEmpty().WithMessage("停用應用程式必須填寫原因，供稽核追溯。")
            .When(request => request.Status == ApplicationStatus.Suspended);
        this.RuleFor(request => request.Reason)
            .NotEmpty().WithMessage("退件必須填寫原因，供申請人修改後重新送審。")
            .When(request => request.Status == ApplicationStatus.Rejected);
    }
}

public class FieldChangeReviewRequestValidator : AbstractValidator<FieldChangeReviewRequest>
{
    public FieldChangeReviewRequestValidator()
    {
        this.RuleFor(request => request.Decision).IsInEnum();
        this.RuleFor(request => request.ReviewVersion)
            .NotEmpty()
            .WithMessage("審核欄位變更必須帶回版本識別。");
        this.RuleFor(request => request.Reason).MaximumLength(500);
        this.RuleFor(request => request.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r))
            .WithMessage("退件欄位變更必須填寫原因，供開發者修改後重新送審。")
            .When(request => request.Decision == FieldChangeDecision.Reject);
    }
}
