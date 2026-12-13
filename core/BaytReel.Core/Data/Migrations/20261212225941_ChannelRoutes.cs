using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelRoutes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channel_routes",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_routes", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_routes_agencies_agency_id",
                        column: x => x.agency_id,
                        principalSchema: "core",
                        principalTable: "agencies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_routes_agency_id_channel",
                schema: "core",
                table: "channel_routes",
                columns: new[] { "agency_id", "channel" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_routes_channel_key",
                schema: "core",
                table: "channel_routes",
                columns: new[] { "channel", "key" },
                unique: true);

            migrationBuilder.Sql(Rls.TenantTable("core", "channel_routes"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_routes",
                schema: "core");
        }
    }
}
