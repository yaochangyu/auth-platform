using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VerifiedPhoneUniqueOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_members_phone_number",
                table: "members");

            migrationBuilder.CreateIndex(
                name: "ix_members_phone_number",
                table: "members",
                column: "phone_number",
                unique: true,
                filter: "phone_verified_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_members_phone_number",
                table: "members");

            migrationBuilder.CreateIndex(
                name: "ix_members_phone_number",
                table: "members",
                column: "phone_number",
                unique: true);
        }
    }
}
