using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace AuthShared;

public record CircuitBreakerCounts(int RevokedApiKeys, long RevokedAuthorizations, long RevokedTokens);

// 開發者應用緊急斷路共用邏輯：由 admin-api（單一應用停用）與 identity-api（會員停權連帶斷路）共用。
// 呼叫端必須已開啟資料庫交易，且若 OpenIddict 使用獨立 DbContext（如 identity-api），須先加入同一交易。
public static class ApplicationCircuitBreaker
{
    public static async Task<CircuitBreakerCounts> TripAsync(
        DbContext dbContext,
        IOpenIddictApplicationManager clients,
        IOpenIddictAuthorizationManager authorizations,
        IOpenIddictTokenManager tokens,
        Guid applicationId,
        string clientId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var revokedKeys = await dbContext.Database.ExecuteSqlAsync(
            $"update developer_api_keys set revoked_at = {now} where application_id = {applicationId} and revoked_at is null",
            cancellationToken);

        long revokedAuthorizations = 0;
        long revokedTokens = 0;
        if (await clients.FindByClientIdAsync(clientId, cancellationToken) is { } client)
        {
            var oidId = (await clients.GetIdAsync(client, cancellationToken))!;
            revokedAuthorizations = await authorizations.RevokeByApplicationIdAsync(oidId, cancellationToken);
            revokedTokens = await tokens.RevokeByApplicationIdAsync(oidId, cancellationToken);
            await UpdateClientPropertiesAsync(clients, client, pendingApproval: null, suspended: true, cancellationToken);
        }

        return new CircuitBreakerCounts(revokedKeys, revokedAuthorizations, revokedTokens);
    }

    // 控制 OpenIddict Client 的審核與停用標記；auth-server 據此決定是否允許授權／換票。
    public static async Task UpdateClientPropertiesAsync(
        IOpenIddictApplicationManager clients,
        object client,
        bool? pendingApproval,
        bool? suspended,
        CancellationToken cancellationToken)
    {
        var descriptor = new OpenIddictApplicationDescriptor();
        await clients.PopulateAsync(descriptor, client, cancellationToken);

        if (pendingApproval == true)
        {
            descriptor.Properties[ClientProperties.PendingApproval] = JsonSerializer.SerializeToElement(true);
        }
        else if (pendingApproval == false)
        {
            descriptor.Properties.Remove(ClientProperties.PendingApproval);
        }

        if (suspended == true)
        {
            descriptor.Properties[ClientProperties.Suspended] = JsonSerializer.SerializeToElement(true);
        }
        else if (suspended == false)
        {
            descriptor.Properties.Remove(ClientProperties.Suspended);
        }

        await clients.UpdateAsync(client, descriptor, cancellationToken);
    }

    public static string BuildSuspendAuditDetailsJson(
        string? reason,
        string clientId,
        CircuitBreakerCounts counts,
        Guid? suspendedMemberId = null) =>
        suspendedMemberId is { } memberId
            ? JsonSerializer.Serialize(new
            {
                reason,
                clientId,
                revokedApiKeys = counts.RevokedApiKeys,
                revokedAuthorizations = counts.RevokedAuthorizations,
                revokedTokens = counts.RevokedTokens,
                suspendedMemberId = memberId.ToString(),
            })
            : JsonSerializer.Serialize(new
            {
                reason,
                clientId,
                revokedApiKeys = counts.RevokedApiKeys,
                revokedAuthorizations = counts.RevokedAuthorizations,
                revokedTokens = counts.RevokedTokens,
            });
}
