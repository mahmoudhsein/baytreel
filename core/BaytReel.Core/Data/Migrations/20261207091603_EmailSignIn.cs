using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailSignIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sign-in moves from phone numbers to email (architecture §4.2). Codes in flight are for phones and
            // last five minutes: they are dropped, and anyone mid-sign-in asks for a new code by email.
            // users.phone_number stays (nullable) so a platform admin can tell who an account without an email
            // belongs to and give it one (PUT /api/admin/users/{id}/email).
            migrationBuilder.Sql("DELETE FROM core.otp_codes;");

            migrationBuilder.DropPrimaryKey(
                name: "pk_otp_codes",
                schema: "core",
                table: "otp_codes");

            migrationBuilder.DropColumn(
                name: "phone_number",
                schema: "core",
                table: "otp_codes");

            migrationBuilder.AlterColumn<string>(
                name: "phone_number",
                schema: "core",
                table: "users",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddColumn<string>(
                name: "email",
                schema: "core",
                table: "users",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "email",
                schema: "core",
                table: "otp_codes",
                type: "character varying(254)",
                maxLength: 254,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "pk_otp_codes",
                schema: "core",
                table: "otp_codes",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ix_users_email",
                schema: "core",
                table: "users",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM core.otp_codes;");
            // Accounts created by email have no phone number to go back to.
            migrationBuilder.Sql("DELETE FROM core.users WHERE phone_number IS NULL;");

            migrationBuilder.DropIndex(
                name: "ix_users_email",
                schema: "core",
                table: "users");

            migrationBuilder.DropPrimaryKey(
                name: "pk_otp_codes",
                schema: "core",
                table: "otp_codes");

            migrationBuilder.DropColumn(
                name: "email",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "email",
                schema: "core",
                table: "otp_codes");

            migrationBuilder.AlterColumn<string>(
                name: "phone_number",
                schema: "core",
                table: "users",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_number",
                schema: "core",
                table: "otp_codes",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "pk_otp_codes",
                schema: "core",
                table: "otp_codes",
                column: "phone_number");
        }
    }
}
