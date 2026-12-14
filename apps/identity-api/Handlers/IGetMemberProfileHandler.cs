using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public interface IGetMemberProfileHandler
{
    Task<MemberProfileResponse?> HandleAsync(Guid memberId, CancellationToken cancellationToken);
}
