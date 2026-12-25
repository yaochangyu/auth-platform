using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRegistrationTokensAndCooldowns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "registration_cooldowns",
                columns: table => new
                {
                    email_hash = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_registration_cooldowns", x => x.email_hash);
                });

            migrationBuilder.CreateTable(
                name: "registration_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    token_hash = table.Column<string>(type: "text", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_registration_tokens", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_registration_cooldowns_requested_at",
                table: "registration_cooldowns",
                column: "requested_at");

            migrationBuilder.CreateIndex(
                name: "ix_registration_tokens_expires_at",
                table: "registration_tokens",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_registration_tokens_token_hash",
                table: "registration_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.Sql("CREATE INDEX ix_registration_tokens_email_lower ON registration_tokens (lower(email));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX ix_registration_tokens_email_lower;");
            migrationBuilder.DropTable(
                name: "registration_tokens");
            migrationBuilder.DropTable(
                name: "registration_cooldowns");
        }
    }
}
