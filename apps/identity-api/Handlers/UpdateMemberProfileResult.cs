using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public record UpdateMemberProfileResult(
    UpdateMemberProfileOutcome Outcome,
    MemberProfileResponse? Profile = null);
