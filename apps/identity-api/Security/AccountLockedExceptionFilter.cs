using IdentityApi.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IdentityApi.Security;

public class AccountLockedExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is PasswordNotSetException)
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/password-not-set",
                Title = "請先設定密碼",
                Detail = "此操作需要目前密碼，但您的帳號尚未設定密碼，請先設定密碼。",
                Status = StatusCodes.Status400BadRequest,
            })
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = { "application/problem+json" },
            };
            context.ExceptionHandled = true;
            return;
        }

        if (context.Exception is not AccountLockedException locked)
        {
            return;
        }

        context.Result = new ObjectResult(new LockoutProblemDetails
        {
            Type = "https://auth.1111.com.tw/errors/account-locked",
            Title = "帳號已因連續驗證失敗遭暫時鎖定",
            Status = StatusCodes.Status423Locked,
            FailedLoginAttempts = locked.Lockout.FailedLoginAttempts,
            LockoutEndAt = locked.Lockout.LockoutEndAt,
        })
        {
            StatusCode = StatusCodes.Status423Locked,
            ContentTypes = { "application/problem+json" },
        };
        context.ExceptionHandled = true;
    }
}
