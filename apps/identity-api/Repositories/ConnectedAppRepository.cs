using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Repositories;

// 經 OpenIddict 的 Manager 讀寫授權與 Token（ADR 0013）；清單查詢為避免逐筆往返，唯讀批次查 OpenIddict 的 EF 實體。
public class ConnectedAppRepository(
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IdentityApiDbContext dbContext,
    AuthServerDbContext authDbContext,
    FieldConsentService fieldConsents,
    TimeProvider timeProvider) : IConnectedAppRepository
{
    public async Task<List<ConnectedAppGrant>> FindActiveGrantsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // 同一個 DbContext 不能一邊串流一邊再查詢，先把授權讀成清單。
        var found = await authorizations.FindAsync(
            memberId.ToString(), client: null, status: Statuses.Valid, type: AuthorizationTypes.Permanent, scopes: null, cancellationToken)
            .ToListAsync(cancellationToken);

        var items = new List<(string Id, Guid GrantId, string? ApplicationId, string[] Scopes, DateTimeOffset AuthorizedAt)>(found.Count);
        foreach (var authorization in found)
        {
            var id = await authorizations.GetIdAsync(authorization, cancellationToken);
            if (!Guid.TryParse(id, out var grantId))
            {
                continue;
            }

            var applicationId = await authorizations.GetApplicationIdAsync(authorization, cancellationToken);
            var scopes = (await authorizations.GetScopesAsync(authorization, cancellationToken)).ToArray();
            var authorizedAt = await authorizations.GetCreationDateAsync(authorization, cancellationToken) ?? DateTimeOffset.MinValue;
            items.Add((id!, grantId, applicationId, scopes, authorizedAt));
        }

        if (items.Count == 0)
        {
            return [];
        }

        var appIds = items.Select(x => x.ApplicationId).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).Cast<string>().ToArray();
        var authIds = items.Select(x => x.Id).Distinct(StringComparer.Ordinal).ToArray();

        var appMap = appIds.Length == 0
            ? new Dictionary<string, (string? ClientId, string? DisplayName)>(StringComparer.Ordinal)
            : await authDbContext.Set<OpenIddictEntityFrameworkCoreApplication>()
                .AsNoTracking()
                .Where(a => appIds.Contains(a.Id!))
                .Select(a => new { a.Id, a.ClientId, a.DisplayName })
                .ToDictionaryAsync(a => a.Id!, a => (a.ClientId, a.DisplayName), StringComparer.Ordinal, cancellationToken);

        var lastUsedMap = await authDbContext.Set<OpenIddictEntityFrameworkCoreToken>()
            .AsNoTracking()
            .Where(t => t.Authorization != null && authIds.Contains(t.Authorization.Id!))
            .GroupBy(t => t.Authorization!.Id!)
            .Select(g => new { AuthId = g.Key, LastUsedAt = g.Max(t => t.CreationDate) })
            .ToDictionaryAsync(x => x.AuthId, x => x.LastUsedAt, StringComparer.Ordinal, cancellationToken);

        var fieldTargets = items
            .Select(x =>
            {
                var clientId = x.ApplicationId is not null && appMap.TryGetValue(x.ApplicationId, out var appInfo)
                    ? appInfo.ClientId
                    : null;
                return (x.Id, clientId ?? string.Empty);
            })
            .Where(x => !string.IsNullOrEmpty(x.Item2))
            .ToList();

        var consentedFieldsMap = await fieldConsents.GetConsentedFieldsForAuthorizationsAsync(fieldTargets, cancellationToken);

        var result = new List<ConnectedAppGrant>(items.Count);
        foreach (var item in items)
        {
            string? clientId = null;
            string? displayName = null;
            if (item.ApplicationId is not null && appMap.TryGetValue(item.ApplicationId, out var appInfo))
            {
                clientId = appInfo.ClientId;
                displayName = appInfo.DisplayName;
            }

            lastUsedMap.TryGetValue(item.Id, out var lastUsedAt);
            var consentedFields = consentedFieldsMap.TryGetValue(item.Id, out var fields)
                ? fields
                : [];

            result.Add(new ConnectedAppGrant(
                item.GrantId,
                displayName ?? clientId ?? string.Empty,
                clientId ?? string.Empty,
                item.Scopes,
                item.AuthorizedAt,
                lastUsedAt is { } used ? new DateTimeOffset(DateTime.SpecifyKind(used, DateTimeKind.Utc)) : null,
                consentedFields));
        }

        return result.OrderByDescending(grant => grant.AuthorizedAt).ToList();
    }

    public async Task<bool> RevokeGrantAsync(Guid grantId, Guid memberId, CancellationToken cancellationToken)
    {
        var id = grantId.ToString();
        var authorization = await authorizations.FindByIdAsync(id, cancellationToken);
        if (authorization is null
            || await authorizations.GetSubjectAsync(authorization, cancellationToken) != memberId.ToString()
            || await authorizations.GetStatusAsync(authorization, cancellationToken) != Statuses.Valid
            || await authorizations.GetTypeAsync(authorization, cancellationToken) != AuthorizationTypes.Permanent)
        {
            return false;
        }

        await tokens.RevokeByAuthorizationIdAsync(id, cancellationToken);
        return await authorizations.TryRevokeAsync(authorization, cancellationToken);
    }

    public async Task<RevokeFieldOutcome> RevokeOptionalFieldAsync(Guid grantId, Guid memberId, string field, CancellationToken cancellationToken)
    {
        var id = grantId.ToString();
        var authorization = await authorizations.FindByIdAsync(id, cancellationToken);
        if (authorization is null
            || await authorizations.GetSubjectAsync(authorization, cancellationToken) != memberId.ToString()
            || await authorizations.GetStatusAsync(authorization, cancellationToken) != Statuses.Valid
            || await authorizations.GetTypeAsync(authorization, cancellationToken) != AuthorizationTypes.Permanent)
        {
            return RevokeFieldOutcome.NotFound;
        }

        var consent = await dbContext.MemberFieldConsents
            .FirstOrDefaultAsync(x => x.AuthorizationId == id && x.Field == field && x.RevokedAt == null, cancellationToken);
        if (consent is null)
        {
            return RevokeFieldOutcome.NotFound;
        }

        var approved = await fieldConsents.GetApprovedAppFieldsAsync(consent.ClientId, cancellationToken);
        var currentApproved = approved.FirstOrDefault(x => x.Field == field);
        if (currentApproved is null)
        {
            return RevokeFieldOutcome.NotFound;
        }

        if (consent.Required && currentApproved.Required)
        {
            return RevokeFieldOutcome.RequiredFieldCannotBeRevoked;
        }

        consent.RevokedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        return RevokeFieldOutcome.Success;
    }

    public Task RevokeAllTokensAsync(Guid memberId, CancellationToken cancellationToken) =>
        InCurrentTransactionAsync(async () => await tokens.RevokeBySubjectAsync(memberId.ToString(), cancellationToken), cancellationToken);

    public Task RevokeAllGrantsAsync(Guid memberId, CancellationToken cancellationToken) =>
        InCurrentTransactionAsync(async () =>
        {
            await tokens.RevokeBySubjectAsync(memberId.ToString(), cancellationToken);
            await authorizations.RevokeBySubjectAsync(memberId.ToString(), cancellationToken);
        }, cancellationToken);

    // 讓 OpenIddict 的寫入加入呼叫端的交易：撤銷與會員變更一起提交或回復（#130）。
    private async Task InCurrentTransactionAsync(Func<Task> revoke, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("撤銷必須在 IdentityApiDbContext 的交易內執行");
        var connectionString = authDbContext.Database.GetConnectionString();
        authDbContext.Database.SetDbConnection(dbContext.Database.GetDbConnection());
        try
        {
            await authDbContext.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
            await revoke();
        }
        finally
        {
            // 解除共用，同一請求後續的授權伺服器讀寫回到自己的連線。
            await authDbContext.Database.UseTransactionAsync(null, CancellationToken.None);
            // 原連線在換上共用連線時已被 EF 釋放，改以連線字串重建；須先卸下共用連線才能設定。
            authDbContext.Database.SetDbConnection(null);
            authDbContext.Database.SetConnectionString(connectionString);
        }
    }
}
