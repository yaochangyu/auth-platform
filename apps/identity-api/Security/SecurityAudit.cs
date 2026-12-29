using System.Text.Json;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

public class AuditUnavailableException(Exception inner) : Exception("稽核紀錄無法寫入", inner);

public static class AuditActions
{
    public const string LoginFailed = "member.login_failed";
    public const string PasswordChange = "member.password_change";
    public const string PasswordReset = "member.password_reset";
    public const string PasswordSet = "member.password_set";
    public const string LdapDrift = "ldap.drift";
    public const string LdapCreate = "member.ldap_create";
    public const string LdapPasswordReset = "member.ldap_password_reset";
    public const string EmailChange = "member.email_change";
    public const string EmailVoid = "member.email_void";
}

public static class LdapDriftReasons
{
    public const string PwdChangedTimeNewer = "pwd_changed_time_newer";
}

// ADR-0016：密碼事件寫入 admin-api 建立的 audit_logs（永久保存、不可改刪）。內容不含密碼、雜湊、驗證碼、權杖；Email 原則上不寫入，惟 member.email_void 依 openldap-integration.md §5.12 保留原 Email。
public class SecurityAudit(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    ILogger<SecurityAudit> logger)
{
    // 寫在呼叫端的 DbContext（與其交易）上。
    public Task WriteAsync(IdentityApiDbContext dbContext, Guid memberId, string action, object details, CancellationToken cancellationToken) =>
        this.WriteTargetAsync(dbContext, memberId, memberId.ToString(), action, details, cancellationToken);

    public Task WriteTargetAsync(IdentityApiDbContext dbContext, Guid actorMemberId, string targetId, string action, object details, CancellationToken cancellationToken) =>
        this.InsertAsync(dbContext, actorMemberId, targetId, action, details, requireTransaction: true, cancellationToken);

    private async Task InsertAsync(IdentityApiDbContext dbContext, Guid actorMemberId, string targetId, string action, object details, bool requireTransaction, CancellationToken cancellationToken)
    {
        var address = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        var clientIp = address?.ToString() ?? "unknown";
        var now = timeProvider.GetUtcNow();
        var json = JsonSerializer.Serialize(details);
        await dbContext.InsertAuditLogAsync(
            now, actorMemberId, clientIp, action, "member", targetId, json, cancellationToken, requireTransaction: requireTransaction);
    }

    // 登入失敗：盡力寫入，失敗只記錯誤日誌，不改變登入回應。
    // 退避中與密碼登入停用後的請求沒有比對任何憑據、數量由呼叫端控制，只進 90 天登入紀錄。
    public async Task LoginFailedAsync(Guid memberId, string reason, string method, CancellationToken cancellationToken)
    {
        if (reason is LoginFailureReasons.Backoff or LoginFailureReasons.PasswordDisabled)
        {
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            await this.InsertAsync(
                scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>(), memberId, memberId.ToString(), AuditActions.LoginFailed, new { reason, method }, requireTransaction: false, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "登入失敗的稽核紀錄寫入失敗（會員 {MemberId}）", memberId);
        }
    }

    // 獨立交易寫入稽核（如 ldap.drift），確保主交易回復或登入被拒時仍確實留存（C3）。
    public async Task WriteIndependentAsync(Guid memberId, string action, object details, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await this.InsertAsync(
                scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>(), memberId, memberId.ToString(), action, details, requireTransaction: false, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "獨立稽核紀錄寫入失敗（會員 {MemberId}，動作 {Action}）", memberId, action);
        }
    }
}
