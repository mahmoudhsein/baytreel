using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialFix : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "fix");

            migrationBuilder.CreateTable(
                name: "exports",
                schema: "fix",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    rows = table.Column<int>(type: "integer", nullable: false),
                    file_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exports", x => x.id);
                    table.UniqueConstraint("ak_exports_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "proposals",
                schema: "fix",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    finding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    old_value = table.Column<string>(type: "text", nullable: true),
                    new_value = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    export_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proposals", x => x.id);
                    table.UniqueConstraint("ak_proposals_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_exports_agency_id_requested_at",
                schema: "fix",
                table: "exports",
                columns: new[] { "agency_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_proposals_agency_id_batch_id",
                schema: "fix",
                table: "proposals",
                columns: new[] { "agency_id", "batch_id" });

            migrationBuilder.CreateIndex(
                name: "ix_proposals_agency_id_export_id",
                schema: "fix",
                table: "proposals",
                columns: new[] { "agency_id", "export_id" });

            migrationBuilder.CreateIndex(
                name: "ix_proposals_agency_id_finding_id",
                schema: "fix",
                table: "proposals",
                columns: new[] { "agency_id", "finding_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_proposals_agency_id_listing_id",
                schema: "fix",
                table: "proposals",
                columns: new[] { "agency_id", "listing_id" });

            migrationBuilder.Sql(Rls.SchemaSetup("fix"));
            migrationBuilder.Sql(Rls.TenantTable("fix", "proposals"));
            migrationBuilder.Sql(Rls.TenantTable("fix", "exports"));
            // The listing lives in the core schema (its own migrations), so the key is added here by hand.
            migrationBuilder.Sql("""
                ALTER TABLE fix.proposals ADD CONSTRAINT fk_proposals_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                ALTER TABLE fix.proposals ADD CONSTRAINT fk_proposals_exports_agency_id_export_id
                    FOREIGN KEY (agency_id, export_id) REFERENCES fix.exports (agency_id, id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "exports",
                schema: "fix");

            migrationBuilder.DropTable(
                name: "proposals",
                schema: "fix");
        }
    }
}
