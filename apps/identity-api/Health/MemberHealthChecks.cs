using System.Reflection;
using System.Text.Json;
using IdentityApi.Directories;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace IdentityApi.Health;

public static class MemberHealthChecks
{
    private static readonly string ServiceVersion =
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";

    public static IHealthChecksBuilder AddMemberHealthChecks(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var builder = services.AddHealthChecks().AddCheck<MemberDbHealthCheck>("PostgreSQL");
        if (!string.IsNullOrWhiteSpace(configuration["Ldap:Url"]))
        {
            builder.AddCheck<LdapHealthCheck>("OpenLDAP", failureStatus: HealthStatus.Degraded);
        }

        return builder;
    }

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

    private sealed class LdapHealthCheck(IDirectoryAccounts directory) : IHealthCheck
    {
        // D4：前一次檢查尚未返回時直接判為異常，不再開新連線，避免匿名端點累積執行緒。
        private static readonly SemaphoreSlim Gate = new(1, 1);

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            if (!await Gate.WaitAsync(0, cancellationToken))
            {
                return new HealthCheckResult(context.Registration.FailureStatus, "OpenLDAP 健康檢查仍在執行中。");
            }

            try
            {
                await directory.CheckHealthAsync(cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex)
            {
                return new HealthCheckResult(context.Registration.FailureStatus, "OpenLDAP 健康檢查失敗。", ex);
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}
