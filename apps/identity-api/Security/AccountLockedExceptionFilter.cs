using IdentityApi.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IdentityApi.Security;

public class AccountLockedExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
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
