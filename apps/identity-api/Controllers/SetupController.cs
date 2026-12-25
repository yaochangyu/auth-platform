using FluentValidation;
using IdentityApi.Contracts;
using IdentityApi.Handlers;
using IdentityApi.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace IdentityApi.Controllers;

[ApiController]
[Route("api/v1/setup")]
public class SetupController(FirstAdminSetupHandler handler, IValidator<CreateFirstAdminRequest> validator) : IdentityApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(SetupStatusResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken cancellationToken) =>
        this.Ok(new SetupStatusResponse(await handler.IsRequiredAsync(cancellationToken)));

    [HttpPost("admin")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(CreateFirstAdminResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateFirstAdmin(CreateFirstAdminRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var result = await handler.CreateAsync(request, clientIp, cancellationToken);
        return result.Outcome switch
        {
            FirstAdminOutcome.Created => this.StatusCode(StatusCodes.Status201Created, result.Response),
            FirstAdminOutcome.WeakPassword => this.ToValidationProblem(result.Validation!, "請求參數驗證失敗"),
            FirstAdminOutcome.Closed => this.Problem(
                type: "https://auth.1111.com.tw/errors/setup-closed",
                title: "初始設定已關閉",
                statusCode: StatusCodes.Status409Conflict),
            FirstAdminOutcome.TokenInvalid => this.Problem(
                type: "https://auth.1111.com.tw/errors/setup-token-invalid",
                title: "啟動權杖錯誤",
                statusCode: StatusCodes.Status403Forbidden),
            FirstAdminOutcome.CredentialsInvalid => this.Problem(
                type: "https://auth.1111.com.tw/errors/setup-credentials-invalid",
                title: "此 Email 已註冊，密碼不正確或尚未設定密碼",
                statusCode: StatusCodes.Status400BadRequest),
            FirstAdminOutcome.Suspended => this.Problem(
                type: "https://auth.1111.com.tw/errors/member-suspended",
                title: "會員帳號已被停權",
                statusCode: StatusCodes.Status403Forbidden),
            FirstAdminOutcome.NotReady => this.Problem(
                type: "https://auth.1111.com.tw/errors/setup-not-ready",
                title: "稽核資料表尚未建立，請確認 admin-api 已啟動後再試",
                statusCode: StatusCodes.Status503ServiceUnavailable),
            FirstAdminOutcome.EmployeeAccountNotAllowed => this.Problem(
                type: "https://auth.1111.com.tw/errors/employee-account-not-allowed",
                title: "員工帳號不可升級為超級管理員",
                statusCode: StatusCodes.Status403Forbidden),
            _ => throw new InvalidOperationException($"未知的結果: {result.Outcome}"),
        };
    }
}
