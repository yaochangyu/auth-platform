using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsOtpRequestMember : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "request_member_id",
                table: "sms_otps",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sms_otps_created_at",
                table: "sms_otps",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_sms_otps_request_member_id_created_at",
                table: "sms_otps",
                columns: new[] { "request_member_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sms_otps_created_at",
                table: "sms_otps");

            migrationBuilder.DropIndex(
                name: "ix_sms_otps_request_member_id_created_at",
                table: "sms_otps");

            migrationBuilder.DropColumn(
                name: "request_member_id",
                table: "sms_otps");
        }
    }
}
