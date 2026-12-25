using System.Diagnostics;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace IdentityApi.Controllers;

[ApiController]
public abstract class IdentityApiControllerBase : ControllerBase
{
    protected ActionResult ToValidationProblem(ValidationResult result, string title)
    {
        var modelState = new ModelStateDictionary();
        foreach (var error in result.Errors)
        {
            modelState.AddModelError(ToCamelCase(error.PropertyName), error.ErrorMessage);
        }

        var problemResult = (ObjectResult)this.ValidationProblem(modelState);
        if (problemResult.Value is ValidationProblemDetails problemDetails)
        {
            problemDetails.Title = title;
            problemDetails.Type = "https://auth.1111.com.tw/errors/validation-failed";
        }

        return problemResult;
    }

    private static string ToCamelCase(string value)
    {
        return string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];
    }

    /// <summary>確保端點處理耗時不少於指定下限，避免計時器提早喚醒或小數毫秒截斷造成時間側信道。</summary>
    protected static async Task EnsureMinimumDurationAsync(
        long startedAt,
        TimeSpan minimumDuration,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var remaining = minimumDuration - Stopwatch.GetElapsedTime(startedAt);
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            // Task.Delay(TimeSpan) 會向零截斷小數毫秒；無條件進位確保不提早喚醒也不在 <1ms 時空轉
            var delayMs = Math.Ceiling(remaining.TotalMilliseconds);
            await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken);
        }
    }
}
