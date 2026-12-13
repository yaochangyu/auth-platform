using MemberApi.Contracts;

namespace MemberApi.Handlers;

public interface IChangePasswordHandler
{
    Task<ChangePasswordResult> HandleAsync(Guid memberId, Guid currentSessionId, ChangePasswordRequest request, CancellationToken cancellationToken);
}
