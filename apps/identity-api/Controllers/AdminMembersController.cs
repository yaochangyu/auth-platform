using System.Security.Claims;
using FluentValidation;
using IdentityApi.Contracts;
using IdentityApi.Handlers;
using IdentityApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace IdentityApi.Controllers;

[ApiController]
[Route("api/v1/admin/members")]
[Authorize(Policy = AdministratorAccess.MemberManagementPolicy)]
public class AdminMembersController(
    MemberSuspensionHandler handler,
    IValidator<MemberSuspensionRequest> suspensionValidator,
    IValidator<MemberReinstatementRequest> reinstatementValidator) : IdentityApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(AdministratorListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Search([FromQuery] string? email, CancellationToken cancellationToken)
    {
        var emailValidator = new InlineValidator<string>();
        emailValidator.RuleFor(value => value).NotEmpty().EmailAddress().MaximumLength(254).OverridePropertyName("Email");
        var validation = await emailValidator.ValidateAsync(email ?? string.Empty, cancellationToken);
        return validation.IsValid
            ? this.Ok(await handler.SearchAsync(email!, cancellationToken))
            : this.ToValidationProblem(validation, "請求參數驗證失敗");
    }

    [HttpPost("suspensions")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(MemberSuspensionResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Suspend(MemberSuspensionRequest request, CancellationToken cancellationToken)
    {
        var validation = await suspensionValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var actorId = Guid.Parse(this.User.FindFirstValue("sub")!);
        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var result = await handler.SuspendAsync(actorId, request, clientIp, cancellationToken);
        return result.Outcome == MemberSuspensionOutcome.Success
            ? this.Ok(result.Suspension)
            : this.MapError(result.Outcome);
    }

    [HttpPost("reinstatements")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(MemberReinstatementResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reinstate(MemberReinstatementRequest request, CancellationToken cancellationToken)
    {
        var validation = await reinstatementValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var actorId = Guid.Parse(this.User.FindFirstValue("sub")!);
        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var result = await handler.ReinstateAsync(actorId, request, clientIp, cancellationToken);
        return result.Outcome == MemberSuspensionOutcome.Success
            ? this.Ok(result.Reinstatement)
            : this.MapError(result.Outcome);
    }

    private ObjectResult MapError(MemberSuspensionOutcome outcome) => outcome switch
    {
        MemberSuspensionOutcome.InvalidCurrentPassword => this.Error(StatusCodes.Status400BadRequest, "invalid-current-password", "目前密碼不正確"),
        MemberSuspensionOutcome.ActorNotAuthorized => this.Error(StatusCodes.Status403Forbidden, "forbidden", "您已無管理權限"),
        MemberSuspensionOutcome.MemberNotFound => this.Error(StatusCodes.Status404NotFound, "member-not-found", "找不到該會員"),
        MemberSuspensionOutcome.CannotSuspendSelf => this.Error(StatusCodes.Status409Conflict, "cannot-suspend-self", "不能停權自己"),
        MemberSuspensionOutcome.CannotSuspendAdministrator => this.Error(StatusCodes.Status409Conflict, "cannot-suspend-administrator", "管理員須先撤銷或降級後才能停權"),
        MemberSuspensionOutcome.CannotReinstateAdministrator => this.Error(StatusCodes.Status409Conflict, "cannot-reinstate-administrator", "管理員須先撤銷或降級後才能復權"),
        MemberSuspensionOutcome.MemberAlreadySuspended => this.Error(StatusCodes.Status409Conflict, "member-already-suspended", "該會員已經是停權狀態"),
        MemberSuspensionOutcome.MemberNotActive => this.Error(StatusCodes.Status409Conflict, "member-not-active", "只能停權啟用中的會員"),
        MemberSuspensionOutcome.MemberNotSuspended => this.Error(StatusCodes.Status409Conflict, "member-not-suspended", "該會員不是停權狀態"),
        MemberSuspensionOutcome.AuditNotReady => this.Error(StatusCodes.Status503ServiceUnavailable, "audit-not-ready", "稽核資料表尚未建立，請確認 admin-api 已啟動後再試"),
        _ => throw new InvalidOperationException($"未知的結果: {outcome}"),
    };

    private ObjectResult Error(int status, string type, string title) =>
        this.Problem(type: $"https://auth.1111.com.tw/errors/{type}", title: title, statusCode: status);
}
