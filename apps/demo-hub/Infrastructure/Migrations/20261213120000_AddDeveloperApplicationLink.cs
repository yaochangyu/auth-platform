using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DemoHub.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDeveloperApplicationLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "developer_application_id",
                table: "demo_sites",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "developer_application_id",
                table: "demo_sites");
        }
    }
}
