using IdentityApi.Tests.Support;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps.OAuth;

[Binding]
public class AdminRoleSteps(AuthorizeSteps authorize)
{
    [Given("該會員的角色為 \"(.*)\"")]
    public async Task Given會員角色(string role)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = role == "employee"
            ? "update members set role = @role, auth_source = 'ldap', password_hash = null, ldap_entry_uuid = coalesce(ldap_entry_uuid, gen_random_uuid()) where id = @id"
            : "update members set role = @role where id = @id";
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("id", authorize.MemberId);
        await command.ExecuteNonQueryAsync();
    }
}
