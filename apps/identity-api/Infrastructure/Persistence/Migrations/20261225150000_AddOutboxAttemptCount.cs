using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxAttemptCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "attempt_count",
                table: "outbox_messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "attempt_count",
                table: "outbox_messages");
        }
    }
}
