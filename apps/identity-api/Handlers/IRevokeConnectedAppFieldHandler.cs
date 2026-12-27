using IdentityApi.Repositories;

namespace IdentityApi.Handlers;

public interface IRevokeConnectedAppFieldHandler
{
    Task<RevokeFieldOutcome> HandleAsync(Guid memberId, Guid appId, string field, CancellationToken cancellationToken);
}
