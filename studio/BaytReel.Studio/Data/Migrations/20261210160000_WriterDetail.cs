using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class WriterDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "writer_detail",
                schema: "studio",
                table: "drafts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "writer_detail",
                schema: "studio",
                table: "drafts");
        }
    }
}
