using IdentityApi.Repositories;

namespace IdentityApi.Handlers;

public class RevokeConnectedAppHandler(IConnectedAppRepository connectedAppRepository) : IRevokeConnectedAppHandler
{
    public async Task<RevokeConnectedAppOutcome> HandleAsync(Guid memberId, Guid grantId, CancellationToken cancellationToken)
    {
        return await connectedAppRepository.RevokeGrantAsync(grantId, memberId, cancellationToken)
            ? RevokeConnectedAppOutcome.Success
            : RevokeConnectedAppOutcome.NotFound;
    }
}
