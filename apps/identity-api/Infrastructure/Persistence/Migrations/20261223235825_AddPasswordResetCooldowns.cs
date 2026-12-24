using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPasswordResetCooldowns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "password_reset_cooldowns",
                columns: table => new
                {
                    email_hash = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_password_reset_cooldowns", x => x.email_hash);
                });

            migrationBuilder.CreateIndex(
                name: "ix_password_reset_cooldowns_requested_at",
                table: "password_reset_cooldowns",
                column: "requested_at");

            // 忘記密碼以不分大小寫查會員（EF 模型無法表達運算式索引）。
            migrationBuilder.Sql("CREATE INDEX ix_members_email_lower ON members (lower(email));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX ix_members_email_lower;");
            migrationBuilder.DropTable(
                name: "password_reset_cooldowns");
        }
    }
}
