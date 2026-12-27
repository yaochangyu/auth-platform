using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMemberFieldConsents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "member_field_consents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    authorization_id = table.Column<string>(type: "text", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "text", nullable: false),
                    field = table.Column<string>(type: "text", nullable: false),
                    required = table.Column<bool>(type: "boolean", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    consented_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_member_field_consents", x => x.id);
                    table.CheckConstraint("ck_member_field_consents_field", "field IN ('nickname', 'email', 'birthday', 'education', 'job_title', 'address', 'phone_number')");
                    table.CheckConstraint("ck_member_field_consents_purpose", "btrim(purpose) <> ''");
                    table.ForeignKey(
                        name: "fk_member_field_consents_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_member_field_consents_authorization_id_field",
                table: "member_field_consents",
                columns: new[] { "authorization_id", "field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_field_consents_member_id_client_id",
                table: "member_field_consents",
                columns: new[] { "member_id", "client_id" });

            // 存量遷移：僅針對既有有效永久授權且非 implicit 第三方應用，依原授權 scopes 遷移 nickname 與 email（皆選填）。
            // 若 developer_applications 已存在，一併對齊該應用須為 Active 且 permissions 含對應 scope，避免產生孤立授權紀錄。
            migrationBuilder.Sql("""
                do $$
                declare has_dev_apps boolean := to_regclass('developer_applications') is not null;
                begin
                    if to_regclass('openiddict_authorizations') is not null
                       and to_regclass('openiddict_applications') is not null then
                        insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at, revoked_at)
                        select gen_random_uuid(), a.id, m.id, oa.client_id, f.field, false, f.purpose, coalesce(a.creation_date, now()), null
                        from openiddict_authorizations a
                        inner join openiddict_applications oa on oa.id = a.application_id
                        inner join members m on m.id::text = a.subject
                        cross join (values
                            ('profile', 'scp:profile', 'nickname', '顯示您的暱稱'),
                            ('email', 'scp:email', 'email', '識別您的電子郵件地址')
                        ) as f(scope_name, scope_perm, field, purpose)
                        where a.type = 'permanent'
                          and a.status = 'valid'
                          and coalesce(oa.consent_type, '') <> 'implicit'
                          and oa.client_id is not null
                          and coalesce(nullif(btrim(a.scopes), ''), '[]')::jsonb ? f.scope_name
                          and (
                              not has_dev_apps
                              or (
                                  exists (select 1 from developer_applications da where da.client_id = oa.client_id and da.status = 0)
                                  and coalesce(nullif(btrim(oa.permissions), ''), '[]')::jsonb ? f.scope_perm
                              )
                          )
                        on conflict (authorization_id, field) do nothing;
                    end if;
                end $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "member_field_consents");
        }
    }
}
