using System.Security.Claims;
using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public interface IGetMemberProfileHandler
{
    Task<MemberProfileResponse?> HandleAsync(Guid memberId, CancellationToken cancellationToken);

    Task<object?> HandleForPrincipalAsync(ClaimsPrincipal user, Guid memberId, CancellationToken cancellationToken);
}
