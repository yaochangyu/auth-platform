using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public interface IListConnectedAppsHandler
{
    Task<ConnectedAppListResponse> HandleAsync(Guid memberId, CancellationToken cancellationToken);
}
