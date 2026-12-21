using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class ZernioSendResult : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_send_at",
                schema: "assistant",
                table: "zernio_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_send_result",
                schema: "assistant",
                table: "zernio_accounts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_send_at",
                schema: "assistant",
                table: "zernio_accounts");

            migrationBuilder.DropColumn(
                name: "last_send_result",
                schema: "assistant",
                table: "zernio_accounts");
        }
    }
}
