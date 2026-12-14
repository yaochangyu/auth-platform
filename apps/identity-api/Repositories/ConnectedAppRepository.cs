using IdentityApi.OAuth;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Repositories;

// 經 OpenIddict 的 Manager 讀寫授權與 Token（ADR 0013），不直接碰 openiddict_* 資料表。
public class ConnectedAppRepository(
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IOpenIddictApplicationManager applications) : IConnectedAppRepository
{
    public async Task<List<ConnectedAppGrant>> FindActiveGrantsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // 同一個 DbContext 不能一邊串流一邊再查詢，先把授權讀成清單。
        var found = await authorizations.FindAsync(
            memberId.ToString(), client: null, status: Statuses.Valid, type: AuthorizationTypes.Permanent, scopes: null, cancellationToken)
            .ToListAsync(cancellationToken);

        var result = new List<ConnectedAppGrant>();
        foreach (var authorization in found)
        {
            var id = await authorizations.GetIdAsync(authorization, cancellationToken);
            if (!Guid.TryParse(id, out var grantId))
            {
                continue;
            }

            var application = await applications.FindByIdAsync(
                await authorizations.GetApplicationIdAsync(authorization, cancellationToken) ?? string.Empty, cancellationToken);
            var clientId = application is null ? null : await applications.GetClientIdAsync(application, cancellationToken);
            var displayName = application is null ? null : await applications.GetDisplayNameAsync(application, cancellationToken);

            DateTimeOffset? lastUsedAt = null;
            foreach (var token in await tokens.FindByAuthorizationIdAsync(id!, cancellationToken).ToListAsync(cancellationToken))
            {
                var created = await tokens.GetCreationDateAsync(token, cancellationToken);
                if (created is not null && (lastUsedAt is null || created > lastUsedAt))
                {
                    lastUsedAt = created;
                }
            }

            result.Add(new ConnectedAppGrant(
                grantId,
                displayName ?? clientId ?? string.Empty,
                clientId ?? string.Empty,
                [.. await authorizations.GetScopesAsync(authorization, cancellationToken)],
                await authorizations.GetCreationDateAsync(authorization, cancellationToken) ?? DateTimeOffset.MinValue,
                lastUsedAt));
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

    public async Task RevokeAllTokensAsync(Guid memberId, CancellationToken cancellationToken) =>
        await tokens.RevokeBySubjectAsync(memberId.ToString(), cancellationToken);

    public async Task RevokeAllGrantsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await RevokeAllTokensAsync(memberId, cancellationToken);
        await authorizations.RevokeBySubjectAsync(memberId.ToString(), cancellationToken);
    }
}
