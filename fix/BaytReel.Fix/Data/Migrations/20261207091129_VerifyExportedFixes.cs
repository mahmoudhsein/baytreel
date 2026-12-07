using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class VerifyExportedFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "applied_at",
                schema: "fix",
                table: "proposals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "live_check",
                schema: "fix",
                table: "proposals",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "verified_at",
                schema: "fix",
                table: "proposals",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "applied_at",
                schema: "fix",
                table: "proposals");

            migrationBuilder.DropColumn(
                name: "live_check",
                schema: "fix",
                table: "proposals");

            migrationBuilder.DropColumn(
                name: "verified_at",
                schema: "fix",
                table: "proposals");
        }
    }
}
