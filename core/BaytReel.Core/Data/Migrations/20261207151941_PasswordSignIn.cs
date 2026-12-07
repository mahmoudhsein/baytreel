using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PasswordSignIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "failed_sign_ins",
                schema: "core",
                table: "users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "locked_until",
                schema: "core",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "password_hash",
                schema: "core",
                table: "users",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sign_up_code",
                schema: "core",
                table: "agencies",
                type: "character varying(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_agencies_sign_up_code",
                schema: "core",
                table: "agencies",
                column: "sign_up_code",
                unique: true);

            // Existing agencies get a code like new ones: four letters of the link name, then six random characters
            // without look-alikes (AgencyCodes). People who signed in with an emailed code get a password from the
            // platform admin (a temporary one, from the users panel).
            migrationBuilder.Sql("""
                UPDATE core.agencies
                SET sign_up_code = rpad(upper(left(regexp_replace(slug, '[^a-z]', '', 'g'), 4)), 4, 'X') || '-' ||
                    (SELECT string_agg(substr('23456789ABCDEFGHJKMNPQRSTUVWXYZ', 1 + floor(random() * 31)::int, 1), '')
                     FROM generate_series(1, 6) WHERE agencies.id IS NOT NULL)
                WHERE sign_up_code IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_agencies_sign_up_code",
                schema: "core",
                table: "agencies");

            migrationBuilder.DropColumn(
                name: "failed_sign_ins",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "locked_until",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "password_hash",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "sign_up_code",
                schema: "core",
                table: "agencies");
        }
    }
}
