using System.Security.Claims;
using IdentityApi.Contracts;
using IdentityApi.OAuth;
using IdentityApi.Repositories;

namespace IdentityApi.Handlers;

public class GetMemberProfileHandler(
    IMemberRepository memberRepository,
    FieldConsentService fieldConsents) : IGetMemberProfileHandler
{
    public async Task<MemberProfileResponse?> HandleAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (member is null)
        {
            return null;
        }

        return new MemberProfileResponse(
            member.Id,
            member.Email,
            member.DisplayName,
            member.Status,
            member.EmailVerifiedAt,
            member.CreatedAt,
            member.UpdatedAt,
            member.Birthday,
            member.Education,
            member.Address,
            member.JobTitle,
            member.AuthSource);
    }

    public async Task<object?> HandleForPrincipalAsync(ClaimsPrincipal user, Guid memberId, CancellationToken cancellationToken)
    {
        var (isThirdParty, filtered) = await fieldConsents.TryGetThirdPartyProfileAsync(user, memberId, cancellationToken);
        if (isThirdParty)
        {
            return filtered;
        }

        return await this.HandleAsync(memberId, cancellationToken);
    }
}
