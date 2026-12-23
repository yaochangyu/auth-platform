using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record AdministratorResponse(Guid MemberId, string Email, string DisplayName, MemberStatus Status, bool IsAdministrator, DateTimeOffset CreatedAt)
{
    public static AdministratorResponse From(Member member) =>
        new(member.Id, member.Email, member.DisplayName, member.Status, member.Role == "admin", member.CreatedAt);
}

public record AdministratorListResponse(IReadOnlyList<AdministratorResponse> Items);

public record AdministratorChangeRequest(Guid MemberId, string? CurrentPassword);
