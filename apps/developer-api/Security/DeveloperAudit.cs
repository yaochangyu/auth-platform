using System.Data.Common;
using System.Text.Json;
using DeveloperApi.Contracts;
using DeveloperApi.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace DeveloperApi.Security;

public class AuditUnavailableException(Exception inner, string title = "稽核紀錄無法寫入，變更未套用，請稍後再試")
    : Exception(title, inner);

public sealed class AuditUnavailableExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AuditUnavailableException exception)
        {
            return;
        }

        var problem = new ProblemDetails
        {
            Type = "https://auth.1111.com.tw/errors/audit-not-ready",
            Title = exception.Message,
            Status = StatusCodes.Status503ServiceUnavailable,
        };
        context.Result = new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable,
            ContentTypes = { "application/problem+json" },
        };
        context.ExceptionHandled = true;
    }
}

public static class DeveloperAuditActions
{
    public const string SecretIssue = "application.secret_issue";
    public const string SecretRevoke = "application.secret_revoke";
    public const string ApiKeyIssue = "application.api_key_issue";
    public const string ApiKeyRevoke = "application.api_key_revoke";
    public const string OAuthConfigUpdate = "application.oauth_config_update";
    public const string Suspend = "application.suspend";

    public static readonly string[] PublicActions =
    [
        SecretIssue,
        SecretRevoke,
        ApiKeyIssue,
        ApiKeyRevoke,
        OAuthConfigUpdate,
        Suspend,
    ];
}

// 寫入與查詢全平台 audit_logs（ADR-0016 延伸）：與業務變更共用同一交易，寫入失敗僅將此 INSERT 的 DbException 轉為 503。
public class DeveloperAudit(
    DeveloperApiDbContext dbContext,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider)
{
    public async Task WriteAsync(
        Guid actorMemberId,
        Guid applicationId,
        string action,
        string? beforeJson,
        string? afterJson,
        string? detailsJson,
        CancellationToken cancellationToken)
    {
        var clientIp = this.ResolveClientIp();
        var now = timeProvider.GetUtcNow();
        var targetId = applicationId.ToString();

        try
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                 insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, before_json, after_json, details_json)
                 values ({now}, {actorMemberId}, {clientIp}, {action}, 'application', {targetId}, cast({beforeJson} as jsonb), cast({afterJson} as jsonb), cast({detailsJson} as jsonb))
                 """,
                cancellationToken);
        }
        catch (DbException ex)
        {
            throw new AuditUnavailableException(ex);
        }
    }

    public async Task<ActivityLogListResponse> ListAsync(
        Guid applicationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var offset = (page - 1L) * pageSize;
        var targetId = applicationId.ToString();
        var allowed = DeveloperAuditActions.PublicActions;

        try
        {
            var total = await dbContext.Database
                .SqlQuery<int>(
                    $"""
                     select count(*)::int as "Value"
                     from audit_logs
                     where target_type = 'application'
                       and target_id = {targetId}
                       and action = any({allowed})
                     """)
                .SingleAsync(cancellationToken);

            var rows = await dbContext.Database
                .SqlQuery<AuditLogQueryRow>(
                    $"""
                     select id, occurred_at, action, before_json::text as before_json, after_json::text as after_json, details_json::text as details_json
                     from audit_logs
                     where target_type = 'application'
                       and target_id = {targetId}
                       and action = any({allowed})
                     order by occurred_at desc, id desc
                     offset {offset} limit {pageSize}
                     """)
                .ToListAsync(cancellationToken);

            var items = rows.Select(row => new ActivityLogItem(
                row.Id,
                row.OccurredAt,
                row.Action,
                FormatSummary(row),
                row.Action == DeveloperAuditActions.Suspend ? "平台管理員" : "開發者")).ToList();

            return new ActivityLogListResponse(items, total, page, pageSize);
        }
        catch (DbException ex)
        {
            throw new AuditUnavailableException(ex, "變更歷史暫時無法讀取，請稍後再試");
        }
    }

    private string ResolveClientIp()
    {
        var address = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        return address?.ToString() ?? "unknown";
    }

    private static string FormatSummary(AuditLogQueryRow row) => row.Action switch
    {
        DeveloperAuditActions.SecretIssue => $"發行 Client Secret（前綴 {ReadJsonString(row.DetailsJson, "prefix")}）",
        DeveloperAuditActions.SecretRevoke => $"作廢 Client Secret（前綴 {ReadJsonString(row.DetailsJson, "prefix")}）",
        DeveloperAuditActions.ApiKeyIssue => $"發行 {ReadJsonString(row.DetailsJson, "environment")} API Key（前綴 {ReadJsonString(row.DetailsJson, "prefix")}）",
        DeveloperAuditActions.ApiKeyRevoke => $"撤銷 API Key（前綴 {ReadJsonString(row.DetailsJson, "prefix")}）",
        DeveloperAuditActions.OAuthConfigUpdate => FormatOAuthSummary(row.BeforeJson, row.AfterJson, row.DetailsJson),
        DeveloperAuditActions.Suspend => FormatSuspendSummary(row.DetailsJson),
        _ => row.Action,
    };

    private static string FormatSuspendSummary(string? detailsJson)
    {
        if (string.IsNullOrEmpty(detailsJson))
        {
            return "停用應用程式，連帶作廢 0 把 API Key、0 筆授權、0 個 Token";
        }

        using var doc = JsonDocument.Parse(detailsJson);
        var root = doc.RootElement;
        var keys = root.TryGetProperty("revokedApiKeys", out var k) ? k.GetInt32() : 0;
        var auths = root.TryGetProperty("revokedAuthorizations", out var a) ? a.GetInt64() : 0;
        var tokens = root.TryGetProperty("revokedTokens", out var t) ? t.GetInt64() : 0;
        return $"停用應用程式，連帶作廢 {keys} 把 API Key、{auths} 筆授權、{tokens} 個 Token";
    }

    private static string FormatOAuthSummary(string? beforeJson, string? afterJson, string? detailsJson)
    {
        if (string.IsNullOrEmpty(beforeJson))
        {
            return "建立初始 OAuth 設定";
        }

        if (string.IsNullOrEmpty(afterJson))
        {
            return "變更 OAuth 設定";
        }

        using var beforeDoc = JsonDocument.Parse(beforeJson);
        using var afterDoc = JsonDocument.Parse(afterJson);
        var before = beforeDoc.RootElement;
        var after = afterDoc.RootElement;

        var parts = new List<string>();
        var beforeType = before.GetProperty("clientType").GetString();
        var afterType = after.GetProperty("clientType").GetString();
        if (!string.Equals(beforeType, afterType, StringComparison.Ordinal))
        {
            parts.Add($"Client 類型由 {beforeType} 改為 {afterType}");
        }

        AddUriDiff(parts, before, after, "redirectUris", "Redirect URI");
        AddUriDiff(parts, before, after, "postLogoutRedirectUris", "Post-Logout Redirect URI");

        var beforeScopes = ReadStringSet(before, "scopes");
        var afterScopes = ReadStringSet(after, "scopes");
        var addedScopes = afterScopes.Except(beforeScopes, StringComparer.Ordinal).Order().ToList();
        var removedScopes = beforeScopes.Except(afterScopes, StringComparer.Ordinal).Order().ToList();
        if (addedScopes.Count > 0)
        {
            parts.Add($"新增範疇 {string.Join("、", addedScopes)}");
        }

        if (removedScopes.Count > 0)
        {
            parts.Add($"移除範疇 {string.Join("、", removedScopes)}");
        }

        if (!string.IsNullOrEmpty(detailsJson))
        {
            using var detailsDoc = JsonDocument.Parse(detailsJson);
            if (detailsDoc.RootElement.TryGetProperty("clearedSecrets", out var cleared) && cleared.GetInt32() > 0)
            {
                parts.Add($"清除 {cleared.GetInt32()} 組 Client Secret");
            }
        }

        return parts.Count > 0 ? string.Join("、", parts) : "變更 OAuth 設定";
    }

    private static void AddUriDiff(List<string> parts, JsonElement before, JsonElement after, string property, string label)
    {
        var beforeSet = ReadStringSet(before, property);
        var afterSet = ReadStringSet(after, property);
        var added = afterSet.Except(beforeSet, StringComparer.Ordinal).Count();
        var removed = beforeSet.Except(afterSet, StringComparer.Ordinal).Count();
        if (added > 0)
        {
            parts.Add($"新增 {added} 筆 {label}");
        }

        if (removed > 0)
        {
            parts.Add($"移除 {removed} 筆 {label}");
        }
    }

    private static HashSet<string> ReadStringSet(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out var arr)
            ? arr.EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];

    private static string ReadJsonString(string? json, string property)
    {
        if (string.IsNullOrEmpty(json))
        {
            return string.Empty;
        }

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(property, out var val) ? val.GetString() ?? string.Empty : string.Empty;
    }

    private sealed class AuditLogQueryRow
    {
        public long Id { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public required string Action { get; set; }
        public string? BeforeJson { get; set; }
        public string? AfterJson { get; set; }
        public string? DetailsJson { get; set; }
    }
}
