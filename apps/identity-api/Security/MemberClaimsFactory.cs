using System.Security.Claims;
using IdentityApi.Entities;

namespace IdentityApi.Security;

public static class MemberClaimsFactory
{
    public static ClaimsPrincipal Build(Member member, string authenticationScheme, Guid sessionId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, member.Id.ToString()),
            new(ClaimTypes.Email, member.Email),
            new(ClaimTypes.Name, member.DisplayName),
            new("status", member.Status.ToString()),
            new(SecurityStampClaimTypes.ClaimType, member.SecurityStamp),
            new(SessionClaimTypes.ClaimType, sessionId.ToString()),
        };
        var identity = new ClaimsIdentity(claims, authenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
