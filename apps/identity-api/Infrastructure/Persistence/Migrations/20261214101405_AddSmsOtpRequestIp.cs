using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsOtpRequestIp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "request_ip",
                table: "sms_otps",
                type: "character varying(45)",
                maxLength: 45,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sms_otps_phone_number_created_at",
                table: "sms_otps",
                columns: new[] { "phone_number", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sms_otps_request_ip_created_at",
                table: "sms_otps",
                columns: new[] { "request_ip", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sms_otps_phone_number_created_at",
                table: "sms_otps");

            migrationBuilder.DropIndex(
                name: "ix_sms_otps_request_ip_created_at",
                table: "sms_otps");

            migrationBuilder.DropColumn(
                name: "request_ip",
                table: "sms_otps");
        }
    }
}
