using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace AuthShared.Web;

/// <summary>
/// 讓 IProblemDetailsService、全域例外處理與手動建立的 ProblemDetails MVC 回應都帶 traceId。
/// </summary>
public static class ProblemDetailsTraceExtensions
{
    public static IServiceCollection AddPlatformProblemDetails(this IServiceCollection services)
    {
        // 經 IProblemDetailsService 寫出的回應，框架本身就會帶 traceId；這裡只需另補手動建立的 ObjectResult
        services.AddProblemDetails();
        services.Configure<MvcOptions>(options =>
            options.Filters.Add<ProblemDetailsTraceIdResultFilter>());
        return services;
    }

    private static void ApplyTraceId(ProblemDetails problemDetails, HttpContext httpContext)
    {
        problemDetails.Extensions.TryAdd("traceId", Activity.Current?.Id ?? httpContext.TraceIdentifier);
    }

    private sealed class ProblemDetailsTraceIdResultFilter : IAlwaysRunResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is ObjectResult { Value: ProblemDetails problemDetails })
            {
                ApplyTraceId(problemDetails, context.HttpContext);
            }
        }

        public void OnResultExecuted(ResultExecutedContext context)
        {
        }
    }
}
