using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveloperApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFieldConsentAddedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "added_at",
                table: "developer_application_field_consents",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "added_at",
                table: "developer_application_field_consents");
        }
    }
}
