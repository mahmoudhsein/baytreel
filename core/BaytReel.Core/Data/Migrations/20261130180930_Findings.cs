using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Findings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "findings",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    check_version = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    severity = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    field = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    current_value = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    suggested_value = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    @params = table.Column<string>(name: "params", type: "jsonb", nullable: false),
                    evidence = table.Column<string>(type: "jsonb", nullable: false),
                    confidence = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_findings", x => x.id);
                    table.ForeignKey(
                        name: "fk_findings_listings_agency_id_listing_id",
                        columns: x => new { x.agency_id, x.listing_id },
                        principalSchema: "core",
                        principalTable: "listings",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_findings_agency_id_listing_id_status",
                schema: "core",
                table: "findings",
                columns: new[] { "agency_id", "listing_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_findings_agency_id_status_check_code",
                schema: "core",
                table: "findings",
                columns: new[] { "agency_id", "status", "check_code" });

            migrationBuilder.Sql(Rls.TenantTable("core", "findings", "SELECT, INSERT, UPDATE"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "findings",
                schema: "core");
        }
    }
}
