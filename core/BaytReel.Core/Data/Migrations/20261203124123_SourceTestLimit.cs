using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SourceTestLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "test_limit",
                schema: "core",
                table: "listing_sources",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "test_limit",
                schema: "core",
                table: "listing_sources");
        }
    }
}
