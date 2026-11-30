using System;
using System.Collections.Generic;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SyncRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "permission_note",
                schema: "core",
                table: "listing_sources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sync_runs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    found = table.Column<int>(type: "integer", nullable: false),
                    created = table.Column<int>(type: "integer", nullable: false),
                    updated = table.Column<int>(type: "integer", nullable: false),
                    unchanged = table.Column<int>(type: "integer", nullable: false),
                    failed_pages = table.Column<int>(type: "integer", nullable: false),
                    mapping_problems = table.Column<int>(type: "integer", nullable: false),
                    missing_fields = table.Column<string>(type: "jsonb", nullable: false),
                    failed_urls = table.Column<List<string>>(type: "text[]", nullable: false),
                    incomplete_reasons = table.Column<List<string>>(type: "text[]", nullable: false),
                    layout_changed = table.Column<bool>(type: "boolean", nullable: false),
                    marked_possibly_removed = table.Column<int>(type: "integer", nullable: false),
                    marked_removed = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sync_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_sync_runs_listing_sources_agency_id_source_id",
                        columns: x => new { x.agency_id, x.source_id },
                        principalSchema: "core",
                        principalTable: "listing_sources",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sync_runs_agency_id_source_id_started_at",
                schema: "core",
                table: "sync_runs",
                columns: new[] { "agency_id", "source_id", "started_at" });

            migrationBuilder.Sql(Rls.TenantTable("core", "sync_runs"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sync_runs",
                schema: "core");

            migrationBuilder.DropColumn(
                name: "permission_note",
                schema: "core",
                table: "listing_sources");
        }
    }
}
