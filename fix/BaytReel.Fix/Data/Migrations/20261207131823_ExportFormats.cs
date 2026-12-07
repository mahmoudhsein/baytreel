using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExportFormats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "by_agent",
                schema: "fix",
                table: "exports",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "format",
                schema: "fix",
                table: "exports",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "csv");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "by_agent",
                schema: "fix",
                table: "exports");

            migrationBuilder.DropColumn(
                name: "format",
                schema: "fix",
                table: "exports");
        }
    }
}
