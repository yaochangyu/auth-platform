using IdentityApi.Directories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IdentityApi.Security;

// 把 LoginGuard 的結果轉成 HTTP 回應：停用 403、等待中 429、造成等待的失敗補上 Retry-After 與 retryAfterSeconds。
public class LoginGuardFilter : IExceptionFilter, IAlwaysRunResultFilter
{
    public void OnException(ExceptionContext context)
    {
        var problem = context.Exception switch
        {
            PasswordNotSetException => new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/password-not-set",
                Title = "請先設定密碼",
                Detail = "此操作需要目前密碼，但您的帳號尚未設定密碼，請先設定密碼。",
                Status = StatusCodes.Status400BadRequest,
            },
            PasswordLoginDisabledException => new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/password-login-disabled",
                Title = "密碼登入已停用，請使用忘記密碼重設",
                Status = StatusCodes.Status403Forbidden,
            },
            PasswordExpiredReentryException => new ProblemDetails
            {
                Type = PasswordExpiryGuard.ErrorType,
                Title = PasswordExpiryGuard.ErrorTitle,
                Status = StatusCodes.Status403Forbidden,
            },
            LoginBackoffException => new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/login-backoff",
                Title = "嘗試次數過多，請稍後再試",
                Status = StatusCodes.Status429TooManyRequests,
            },
            PasswordReusedException => Reused(),
            DirectoryPasswordPolicyException policy when policy.IsReused => Reused(),
            DirectoryPasswordPolicyException => WeakDirectoryPassword(),
            DirectoryUnavailableException => new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/directory-unavailable",
                Title = "目錄服務暫時無法使用，請稍後再試",
                Status = StatusCodes.Status503ServiceUnavailable,
            },
            AuditUnavailableException => new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/audit-not-ready",
                Title = "稽核紀錄無法寫入，密碼未變更，請稍後再試",
                Status = StatusCodes.Status503ServiceUnavailable,
            },
            _ => null,
        };
        if (problem is null)
        {
            return;
        }

        if (context.Exception is LoginBackoffException backoff)
        {
            context.HttpContext.Items[LoginGuard.RetryAfterItem] = backoff.RetryAfterSeconds;
        }

        context.Result = new ObjectResult(problem) { StatusCode = problem.Status, ContentTypes = { "application/problem+json" } };
        context.ExceptionHandled = true;
    }

    private static ValidationProblemDetails WeakDirectoryPassword() => new(new Dictionary<string, string[]>
    {
        ["newPassword"] = ["新密碼不符合密碼強度政策。"],
    })
    {
        Type = "https://auth.1111.com.tw/errors/validation-error",
        Title = "新密碼不符合密碼強度政策",
        Status = StatusCodes.Status400BadRequest,
    };

    private static ValidationProblemDetails Reused() => new(new Dictionary<string, string[]>
    {
        ["newPassword"] = ["不可與目前或最近 3 次用過的密碼相同。"],
    })
    {
        Type = "https://auth.1111.com.tw/errors/password-reused",
        Title = "新密碼不可與目前或最近 3 次用過的密碼相同",
        Status = StatusCodes.Status400BadRequest,
    };

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.HttpContext.Items[LoginGuard.RetryAfterItem] is int seconds && context.Result is ObjectResult { Value: ProblemDetails problem })
        {
            problem.Extensions["retryAfterSeconds"] = seconds;
            context.HttpContext.Response.Headers.RetryAfter = seconds.ToString();
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
