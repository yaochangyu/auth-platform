using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <summary>#123：既有 admin 全部升為 super_admin（openldap-integration.md §10.1）。只改資料，模型不變。</summary>
    public partial class SuperAdminRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            // audit_logs 由 admin-api 的 migration 建立，全新環境可能尚不存在。沒有真實操作者，actor 用全零 GUID。
            migrationBuilder.Sql("""
                do $$
                declare ids uuid[];
                begin
                    with promoted as (update members set role = 'super_admin' where role = 'admin' returning id)
                    select array_agg(id) into ids from promoted;

                    if ids is not null and to_regclass('audit_logs') is not null then
                        insert into audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, details_json)
                        values (now(), '00000000-0000-0000-0000-000000000000', 'system', 'super_admin.migrate', 'system', 'members',
                            jsonb_build_object('count', cardinality(ids), 'memberIds', to_jsonb(ids)));
                    end if;
                end $$;
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("update members set role = 'admin' where role = 'super_admin';");
    }
}
