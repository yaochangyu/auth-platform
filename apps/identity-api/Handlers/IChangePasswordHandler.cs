using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public interface IChangePasswordHandler
{
    Task<ChangePasswordResult> HandleAsync(Guid memberId, Guid currentSessionId, ChangePasswordRequest request, CancellationToken cancellationToken);
}
