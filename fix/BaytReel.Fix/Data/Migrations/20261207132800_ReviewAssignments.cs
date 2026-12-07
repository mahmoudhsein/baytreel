using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "assignments",
                schema: "fix",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignments", x => new { x.agency_id, x.listing_id });
                });

            migrationBuilder.CreateTable(
                name: "review_presence",
                schema: "fix",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_presence", x => new { x.agency_id, x.user_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_assignments_agency_id_assigned_to_user_id",
                schema: "fix",
                table: "assignments",
                columns: new[] { "agency_id", "assigned_to_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_review_presence_agency_id_listing_id",
                schema: "fix",
                table: "review_presence",
                columns: new[] { "agency_id", "listing_id" });

            migrationBuilder.Sql(Rls.TenantTable("fix", "assignments"));
            migrationBuilder.Sql(Rls.TenantTable("fix", "review_presence"));
            // Listings and memberships live in the core schema (its own migrations), so the keys are added here by
            // hand. Someone who leaves the agency drops their assignments and presence with them.
            migrationBuilder.Sql("""
                ALTER TABLE fix.assignments ADD CONSTRAINT fk_assignments_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                ALTER TABLE fix.assignments ADD CONSTRAINT fk_assignments_memberships_agency_id_assigned_to_user_id
                    FOREIGN KEY (agency_id, assigned_to_user_id) REFERENCES core.memberships (agency_id, user_id) ON DELETE CASCADE;
                ALTER TABLE fix.review_presence ADD CONSTRAINT fk_review_presence_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                ALTER TABLE fix.review_presence ADD CONSTRAINT fk_review_presence_memberships_agency_id_user_id
                    FOREIGN KEY (agency_id, user_id) REFERENCES core.memberships (agency_id, user_id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assignments",
                schema: "fix");

            migrationBuilder.DropTable(
                name: "review_presence",
                schema: "fix");
        }
    }
}
