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
[Route("api/v1/admin/administrators")]
[Authorize(Policy = AdministratorAccess.Policy)]
public class AdministratorsController(AdministratorHandler handler, IValidator<AdministratorChangeRequest> validator) : IdentityApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(AdministratorListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        this.Ok(await handler.ListAsync(cancellationToken));

    [HttpGet("candidates")]
    [ProducesResponseType(typeof(AdministratorListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Candidates([FromQuery] string? email, CancellationToken cancellationToken)
    {
        var emailValidator = new InlineValidator<string>();
        emailValidator.RuleFor(value => value).NotEmpty().EmailAddress().MaximumLength(254).OverridePropertyName("Email");
        var validation = await emailValidator.ValidateAsync(email ?? string.Empty, cancellationToken);
        return validation.IsValid
            ? this.Ok(await handler.SearchAsync(email!, cancellationToken))
            : this.ToValidationProblem(validation, "請求參數驗證失敗");
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(AdministratorResponse), StatusCodes.Status201Created)]
    public Task<IActionResult> Grant(AdministratorChangeRequest request, CancellationToken cancellationToken) =>
        this.ChangeAsync(request, AdministratorChange.Grant, cancellationToken);

    [HttpPost("revocations")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Revoke(AdministratorChangeRequest request, CancellationToken cancellationToken) =>
        this.ChangeAsync(request, AdministratorChange.Revoke, cancellationToken);

    [HttpPost("super-admins")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(AdministratorResponse), StatusCodes.Status201Created)]
    public Task<IActionResult> Promote(AdministratorChangeRequest request, CancellationToken cancellationToken) =>
        this.ChangeAsync(request, AdministratorChange.Promote, cancellationToken);

    [HttpPost("super-admins/revocations")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Demote(AdministratorChangeRequest request, CancellationToken cancellationToken) =>
        this.ChangeAsync(request, AdministratorChange.Demote, cancellationToken);

    private async Task<IActionResult> ChangeAsync(AdministratorChangeRequest request, AdministratorChange change, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        // 授權政策已保證 sub 是會員識別碼。
        var actorId = Guid.Parse(this.User.FindFirstValue("sub")!);
        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var result = await handler.ChangeAsync(actorId, request, change, clientIp, cancellationToken);
        return result.Outcome switch
        {
            AdministratorOutcome.Success => change is AdministratorChange.Grant or AdministratorChange.Promote
                ? this.StatusCode(StatusCodes.Status201Created, result.Member)
                : this.NoContent(),
            AdministratorOutcome.InvalidCurrentPassword => this.Error(StatusCodes.Status400BadRequest, "invalid-current-password", "目前密碼不正確"),
            AdministratorOutcome.ActorNotAdministrator => this.Error(StatusCodes.Status403Forbidden, "forbidden", "您已不是超級管理員"),
            AdministratorOutcome.CannotRevokeSelf => this.Error(StatusCodes.Status409Conflict, "cannot-revoke-self", "不能撤銷自己的管理員權限"),
            AdministratorOutcome.MemberNotFound => this.Error(StatusCodes.Status404NotFound, "member-not-found", "找不到該會員"),
            AdministratorOutcome.AlreadyAdministrator => this.Error(StatusCodes.Status409Conflict, "already-administrator", "該會員已經是管理員"),
            AdministratorOutcome.MemberNotActive => this.Error(StatusCodes.Status409Conflict, "member-not-active", "只能指派啟用中的會員"),
            AdministratorOutcome.NotAdministrator => this.Error(StatusCodes.Status409Conflict, "not-administrator", "該會員不是管理員"),
            AdministratorOutcome.CannotDemoteSelf => this.Error(StatusCodes.Status409Conflict, "cannot-demote-self", "不能降級自己"),
            AdministratorOutcome.SuperAdministratorMustBeDemoted => this.Error(StatusCodes.Status409Conflict, "super-administrator-must-be-demoted", "超級管理員須先降級為管理員"),
            AdministratorOutcome.AlreadySuperAdministrator => this.Error(StatusCodes.Status409Conflict, "already-super-administrator", "該會員已經是超級管理員"),
            AdministratorOutcome.NotSuperAdministrator => this.Error(StatusCodes.Status409Conflict, "not-super-administrator", "該會員不是超級管理員"),
            AdministratorOutcome.EmployeeAccountNotAllowed => this.Error(StatusCodes.Status409Conflict, "employee-account-not-allowed", "員工帳號不可指派為超級管理員"),
            AdministratorOutcome.AuditNotReady => this.Error(StatusCodes.Status503ServiceUnavailable, "audit-not-ready", "稽核資料表尚未建立，請確認 admin-api 已啟動後再試"),
            _ => throw new InvalidOperationException($"未知的結果: {result.Outcome}"),
        };
    }

    private ObjectResult Error(int status, string type, string title) =>
        this.Problem(type: $"https://auth.1111.com.tw/errors/{type}", title: title, statusCode: status);
}
