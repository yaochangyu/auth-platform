using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalIdentityUnlinkedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "unlinked_at",
                table: "external_identities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_external_identities_member_id_provider",
                table: "external_identities",
                columns: new[] { "member_id", "provider" },
                unique: true,
                filter: "unlinked_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_external_identities_member_id_provider",
                table: "external_identities");

            migrationBuilder.DropColumn(
                name: "unlinked_at",
                table: "external_identities");
        }
    }
}
