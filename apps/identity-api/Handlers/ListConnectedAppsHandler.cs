using IdentityApi.Contracts;
using IdentityApi.Repositories;

namespace IdentityApi.Handlers;

public class ListConnectedAppsHandler(IConnectedAppRepository connectedAppRepository) : IListConnectedAppsHandler
{
    public async Task<ConnectedAppListResponse> HandleAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var grants = await connectedAppRepository.FindActiveGrantsAsync(memberId, cancellationToken);

        var items = grants
            .Select(grant => new ConnectedAppDto(
                grant.Id,
                grant.AppName,
                grant.AppIdentifier,
                null,
                grant.Scopes,
                grant.AuthorizedAt,
                grant.LastUsedAt,
                grant.ConsentedFields))
            .ToList();

        return new ConnectedAppListResponse(items, items.Count);
    }
}
