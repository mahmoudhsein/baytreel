using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_review_runs",
                schema: "fix",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    limit = table.Column<int>(type: "integer", nullable: true),
                    listings = table.Column<int>(type: "integer", nullable: false),
                    unchanged = table.Column<int>(type: "integer", nullable: false),
                    raised = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    batch_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    error = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_review_runs", x => x.id);
                    table.UniqueConstraint("ak_ai_review_runs_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "ai_reviewed_listings",
                schema: "fix",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_reviewed_listings", x => new { x.agency_id, x.listing_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_review_runs_agency_id_requested_at",
                schema: "fix",
                table: "ai_review_runs",
                columns: new[] { "agency_id", "requested_at" });

            migrationBuilder.Sql(Rls.TenantTable("fix", "ai_review_runs"));
            migrationBuilder.Sql(Rls.TenantTable("fix", "ai_reviewed_listings"));
            // The listing lives in the core schema (its own migrations), so the key is added here by hand.
            migrationBuilder.Sql("""
                ALTER TABLE fix.ai_reviewed_listings ADD CONSTRAINT fk_ai_reviewed_listings_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_review_runs",
                schema: "fix");

            migrationBuilder.DropTable(
                name: "ai_reviewed_listings",
                schema: "fix");
        }
    }
}
