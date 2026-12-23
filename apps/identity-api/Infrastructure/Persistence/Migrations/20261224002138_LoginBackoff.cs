using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LoginBackoff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "failed_login_attempts",
                table: "members");

            migrationBuilder.DropColumn(
                name: "lockout_end_at",
                table: "members");

            migrationBuilder.CreateTable(
                name: "login_backoffs",
                columns: table => new
                {
                    account_key = table.Column<string>(type: "text", nullable: false),
                    ip = table.Column<string>(type: "text", nullable: false),
                    failed_count = table.Column<int>(type: "integer", nullable: false),
                    last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_backoffs", x => new { x.account_key, x.ip });
                });

            migrationBuilder.CreateTable(
                name: "login_throttles",
                columns: table => new
                {
                    account_key = table.Column<string>(type: "text", nullable: false),
                    failed_count = table.Column<int>(type: "integer", nullable: false),
                    disabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    second_factor_failures = table.Column<int>(type: "integer", nullable: false),
                    last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_throttles", x => x.account_key);
                });

            migrationBuilder.CreateIndex(
                name: "ix_login_backoffs_last_failure_at",
                table: "login_backoffs",
                column: "last_failure_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "login_backoffs");

            migrationBuilder.DropTable(
                name: "login_throttles");

            migrationBuilder.AddColumn<int>(
                name: "failed_login_attempts",
                table: "members",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "lockout_end_at",
                table: "members",
                type: "timestamp with time zone",
                nullable: true);
        }
    }
}
