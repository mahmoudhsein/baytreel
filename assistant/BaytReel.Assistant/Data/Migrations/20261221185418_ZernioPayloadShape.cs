using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class ZernioPayloadShape : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "last_payload_shape",
                schema: "assistant",
                table: "zernio_accounts",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_payload_shape",
                schema: "assistant",
                table: "zernio_accounts");
        }
    }
}
