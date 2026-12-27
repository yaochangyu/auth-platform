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
            // 測試環境可能單獨執行 IdentityApi Migration，需先確認 OpenIddict 資料表已存在。
            migrationBuilder.Sql("""
                do $$
                begin
                    if to_regclass('openiddict_authorizations') is not null
                       and to_regclass('openiddict_applications') is not null then
                        insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at, revoked_at)
                        select gen_random_uuid(), a.id, m.id, oa.client_id, 'nickname', false, '顯示您的暱稱', coalesce(a.creation_date, now()), null
                        from openiddict_authorizations a
                        inner join openiddict_applications oa on oa.id = a.application_id
                        inner join members m on m.id::text = a.subject
                        where a.type = 'permanent'
                          and a.status = 'valid'
                          and coalesce(oa.consent_type, '') <> 'implicit'
                          and oa.client_id is not null
                          and coalesce(a.scopes, '[]')::jsonb ? 'profile'
                        on conflict (authorization_id, field) do nothing;

                        insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at, revoked_at)
                        select gen_random_uuid(), a.id, m.id, oa.client_id, 'email', false, '識別您的電子郵件地址', coalesce(a.creation_date, now()), null
                        from openiddict_authorizations a
                        inner join openiddict_applications oa on oa.id = a.application_id
                        inner join members m on m.id::text = a.subject
                        where a.type = 'permanent'
                          and a.status = 'valid'
                          and coalesce(oa.consent_type, '') <> 'implicit'
                          and oa.client_id is not null
                          and coalesce(a.scopes, '[]')::jsonb ? 'email'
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
