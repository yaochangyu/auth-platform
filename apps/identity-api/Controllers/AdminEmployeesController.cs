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
[Route("api/v1/admin/employees")]
[Authorize(Policy = AdministratorAccess.Policy)]
public class AdminEmployeesController(
    CreateEmployeeHandler handler,
    IValidator<CreateEmployeeRequest> validator) : IdentityApiControllerBase
{
    [HttpPost]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(CreateEmployeeResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(CreateEmployeeRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var actorId = Guid.Parse(this.User.FindFirstValue("sub")!);
        CreateEmployeeResult result;
        try
        {
            result = await handler.CreateAsync(actorId, request, cancellationToken);
        }
        catch (IdentityApi.Directories.DirectoryUnavailableException)
        {
            return this.Error(StatusCodes.Status503ServiceUnavailable, "directory-unavailable", "員工目錄服務暫時無法使用，請稍後再試");
        }

        if (result.Outcome == CreateEmployeeOutcome.Success)
        {
            this.Response.Headers.CacheControl = "no-store";
            return this.StatusCode(StatusCodes.Status201Created, result.Response);
        }

        return this.MapError(result);
    }

    private ObjectResult MapError(CreateEmployeeResult result)
    {
        if (result.Outcome == CreateEmployeeOutcome.EmailInUse)
        {
            var problem = this.Problem(
                type: "https://auth.1111.com.tw/errors/email-in-use",
                title: "此 Email 已被使用",
                statusCode: StatusCodes.Status409Conflict);
            if (result.Occupier is { } occupier && problem.Value is ProblemDetails details)
            {
                details.Extensions["memberId"] = occupier.MemberId;
                details.Extensions["status"] = occupier.Status.ToString();
                details.Extensions["role"] = occupier.Role;
                details.Extensions["emailVerified"] = occupier.EmailVerified;
            }

            return problem;
        }

        return result.Outcome switch
        {
            CreateEmployeeOutcome.InvalidCurrentPassword => this.Error(StatusCodes.Status400BadRequest, "invalid-current-password", "目前密碼不正確"),
            CreateEmployeeOutcome.ActorNotAuthorized => this.Error(StatusCodes.Status403Forbidden, "forbidden", "您已無超級管理員權限"),
            CreateEmployeeOutcome.CannotVoidEmail => this.Error(StatusCodes.Status409Conflict, "cannot-void-email", "此帳號不符合 Email 作廢條件"),
            CreateEmployeeOutcome.AuditNotReady => this.Error(StatusCodes.Status503ServiceUnavailable, "audit-not-ready", "稽核資料表尚未建立，請確認 admin-api 已啟動後再試"),
            _ => throw new InvalidOperationException($"未知的結果: {result.Outcome}"),
        };
    }

    private ObjectResult Error(int status, string type, string title) =>
        this.Problem(type: $"https://auth.1111.com.tw/errors/{type}", title: title, statusCode: status);
}
