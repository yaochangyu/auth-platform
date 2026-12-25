using IdentityApi.Entities;

namespace IdentityApi.Contracts;

public record AdministratorResponse(Guid MemberId, string Email, string DisplayName, MemberStatus Status, bool IsAdministrator, string Role, string AuthSource, DateTimeOffset CreatedAt)
{
    public static AdministratorResponse From(Member member) =>
        new(member.Id, member.Email, member.DisplayName, member.Status, MemberRoles.IsAdministrator(member.Role), member.Role, member.AuthSource, member.CreatedAt);
}

public record AdministratorListResponse(IReadOnlyList<AdministratorResponse> Items);

public record AdministratorChangeRequest(Guid MemberId, string? CurrentPassword);
