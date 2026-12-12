using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class LeadDraft : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "draft_error",
                schema: "assistant",
                table: "leads",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "draft_text",
                schema: "assistant",
                table: "leads",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "draft_error",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "draft_text",
                schema: "assistant",
                table: "leads");
        }
    }
}
