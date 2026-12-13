using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveloperApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationReviewFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "organization_name",
                table: "developer_applications",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purpose",
                table: "developer_applications",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "review_comment",
                table: "developer_applications",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviewed_at",
                table: "developer_applications",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "organization_name",
                table: "developer_applications");

            migrationBuilder.DropColumn(
                name: "purpose",
                table: "developer_applications");

            migrationBuilder.DropColumn(
                name: "review_comment",
                table: "developer_applications");

            migrationBuilder.DropColumn(
                name: "reviewed_at",
                table: "developer_applications");
        }
    }
}
