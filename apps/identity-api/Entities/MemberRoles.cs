namespace IdentityApi.Entities;

// #123（ADR-0017）：角色路徑 member ⇄ admin ⇄ super_admin，不可跳級。employee 的建立屬 #125。
public static class MemberRoles
{
    public const string Member = "member";
    public const string Employee = "employee";
    public const string Admin = "admin";
    public const string SuperAdmin = "super_admin";

    public static bool IsAdministrator(string role) => role is Admin or SuperAdmin;
}
