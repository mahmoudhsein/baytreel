using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "current_file_key",
                schema: "core",
                table: "listing_sources",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "current_file_uploaded_at",
                schema: "core",
                table: "listing_sources",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "current_file_key",
                schema: "core",
                table: "listing_sources");

            migrationBuilder.DropColumn(
                name: "current_file_uploaded_at",
                schema: "core",
                table: "listing_sources");
        }
    }
}
