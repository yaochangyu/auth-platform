using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveloperApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationFieldConsents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "field_change_status",
                table: "developer_applications",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "field_change_review_comment",
                table: "developer_applications",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "developer_application_field_consents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "text", nullable: false),
                    field = table.Column<string>(type: "text", nullable: false),
                    required = table.Column<bool>(type: "boolean", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_developer_application_field_consents", x => x.id);
                    table.CheckConstraint("ck_developer_application_field_consents_field", "field IN ('nickname', 'email', 'birthday', 'education', 'job_title', 'address', 'phone_number')");
                    table.CheckConstraint("ck_developer_application_field_consents_purpose", "btrim(purpose) <> ''");
                    table.CheckConstraint("ck_developer_application_field_consents_stage", "stage IN ('approved', 'pending')");
                    table.ForeignKey(
                        name: "fk_developer_application_field_consents_developer_applications",
                        column: x => x.application_id,
                        principalTable: "developer_applications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_developer_application_field_consents_application_id_stage_f",
                table: "developer_application_field_consents",
                columns: new[] { "application_id", "stage", "field" },
                unique: true);

            // 存量遷移：僅為既有的 Active 且非 implicit 第三方應用，依原 OpenIddict permissions 遷移 nickname 與 email（皆選填）。
            // 測試環境可能單獨執行 DeveloperApi Migration，需先確認 openiddict_applications 已存在。
            migrationBuilder.Sql("""
                do $$
                begin
                    if to_regclass('openiddict_applications') is not null then
                        insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
                        select gen_random_uuid(), da.id, 'approved', f.field, false, f.purpose
                        from developer_applications da
                        inner join openiddict_applications oa on oa.client_id = da.client_id
                        cross join (values
                            ('scp:profile', 'nickname', '顯示您的暱稱'),
                            ('scp:email', 'email', '識別您的電子郵件地址')
                        ) as f(scope_perm, field, purpose)
                        where da.status = 0
                          and coalesce(oa.consent_type, '') <> 'implicit'
                          and coalesce(nullif(btrim(oa.permissions), ''), '[]')::jsonb ? f.scope_perm
                        on conflict (application_id, stage, field) do nothing;
                    end if;
                end $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "developer_application_field_consents");

            migrationBuilder.DropColumn(
                name: "field_change_status",
                table: "developer_applications");

            migrationBuilder.DropColumn(
                name: "field_change_review_comment",
                table: "developer_applications");
        }
    }
}
