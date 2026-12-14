using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public interface IUpdateMemberProfileHandler
{
    Task<UpdateMemberProfileResult> HandleAsync(
        Guid memberId,
        UpdateMemberProfileRequest request,
        CancellationToken cancellationToken);
}
