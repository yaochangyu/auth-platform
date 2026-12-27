using IdentityApi.Repositories;

namespace IdentityApi.Handlers;

public class RevokeConnectedAppFieldHandler(IConnectedAppRepository connectedAppRepository) : IRevokeConnectedAppFieldHandler
{
    public Task<RevokeFieldOutcome> HandleAsync(Guid memberId, Guid appId, string field, CancellationToken cancellationToken) =>
        connectedAppRepository.RevokeOptionalFieldAsync(appId, memberId, field, cancellationToken);
}
