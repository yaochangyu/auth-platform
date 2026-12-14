using System.Reflection;
using System.Text.Json;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace IdentityApi.Health;

public static class MemberHealthChecks
{
    private static readonly string ServiceVersion =
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";

    public static IHealthChecksBuilder AddMemberHealthChecks(this IServiceCollection services) =>
        services.AddHealthChecks().AddCheck<MemberDbHealthCheck>("PostgreSQL");

    public static IEndpointConventionBuilder MapMemberHealthChecks(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/health") =>
        endpoints.MapHealthChecks(pattern, new HealthCheckOptions
        {
            ResponseWriter = WriteHealthResponseAsync,
        }).AllowAnonymous();

    private static Task WriteHealthResponseAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var timestamp = context.RequestServices.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow;

        var payload = new
        {
            status = report.Status.ToString(),
            timestamp,
            version = ServiceVersion,
            checks = report.Entries.Select(entry => new
            {
                component = entry.Key,
                status = entry.Value.Status == HealthStatus.Healthy ? "Healthy" : "Unhealthy",
                latencyMs = entry.Value.Duration.TotalMilliseconds,
            }),
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload));
    }

    private sealed class MemberDbHealthCheck(IdentityApiDbContext dbContext) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var ok = await dbContext.Database.CanConnectAsync(cancellationToken);
                return ok
                    ? HealthCheckResult.Healthy()
                    : HealthCheckResult.Unhealthy("無法連線至 PostgreSQL 資料庫。");
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("資料庫健康檢查失敗。", ex);
            }
        }
    }
}
