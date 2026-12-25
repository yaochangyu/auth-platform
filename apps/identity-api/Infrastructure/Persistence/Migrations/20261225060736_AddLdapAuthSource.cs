using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLdapAuthSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #125 §10.1：升版前檢查僅大小寫不同的重複 Email，若有重複直接失敗阻擋遷移。
            migrationBuilder.Sql("""
                DO $$
                DECLARE dup text;
                BEGIN
                    SELECT lower(email) INTO dup FROM members GROUP BY 1 HAVING count(*) > 1 LIMIT 1;
                    IF dup IS NOT NULL THEN
                        RAISE EXCEPTION 'Cannot migrate to case-insensitive unique email: duplicate email found for %', dup;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "ix_members_email",
                table: "members");

            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_members_email_lower;");
            migrationBuilder.Sql("CREATE UNIQUE INDEX ix_members_email_lower ON members (lower(email));");

            migrationBuilder.AddColumn<bool>(
                name: "password_reset_required",
                table: "verification_tokens",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "auth_source",
                table: "members",
                type: "text",
                nullable: false,
                defaultValue: "database");

            migrationBuilder.AddColumn<Guid>(
                name: "ldap_entry_uuid",
                table: "members",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_members_ldap_entry_uuid",
                table: "members",
                column: "ldap_entry_uuid",
                unique: true,
                filter: "ldap_entry_uuid IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_members_employee_ldap",
                table: "members",
                sql: "role <> 'employee' OR auth_source = 'ldap'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_members_ldap_password",
                table: "members",
                sql: "auth_source <> 'ldap' OR (password_hash IS NULL AND ldap_entry_uuid IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_members_member_database",
                table: "members",
                sql: "role <> 'member' OR auth_source = 'database'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_members_super_admin_database",
                table: "members",
                sql: "role <> 'super_admin' OR auth_source = 'database'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_members_email_lower;");

            migrationBuilder.DropIndex(
                name: "ix_members_ldap_entry_uuid",
                table: "members");

            migrationBuilder.DropCheckConstraint(
                name: "ck_members_employee_ldap",
                table: "members");

            migrationBuilder.DropCheckConstraint(
                name: "ck_members_ldap_password",
                table: "members");

            migrationBuilder.DropCheckConstraint(
                name: "ck_members_member_database",
                table: "members");

            migrationBuilder.DropCheckConstraint(
                name: "ck_members_super_admin_database",
                table: "members");

            migrationBuilder.DropColumn(
                name: "password_reset_required",
                table: "verification_tokens");

            migrationBuilder.DropColumn(
                name: "auth_source",
                table: "members");

            migrationBuilder.DropColumn(
                name: "ldap_entry_uuid",
                table: "members");

            migrationBuilder.CreateIndex(
                name: "ix_members_email",
                table: "members",
                column: "email",
                unique: true);

            migrationBuilder.Sql("CREATE INDEX ix_members_email_lower ON members (lower(email));");
        }
    }
}
