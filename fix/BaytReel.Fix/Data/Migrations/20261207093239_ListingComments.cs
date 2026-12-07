using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class ListingComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "comments",
                schema: "fix",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_comments", x => x.id);
                    table.UniqueConstraint("ak_comments_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_comments_agency_id_listing_id_created_at",
                schema: "fix",
                table: "comments",
                columns: new[] { "agency_id", "listing_id", "created_at" });

            migrationBuilder.Sql(Rls.TenantTable("fix", "comments"));
            // The listing lives in the core schema (its own migrations), so the key is added here by hand.
            migrationBuilder.Sql("""
                ALTER TABLE fix.comments ADD CONSTRAINT fk_comments_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "comments",
                schema: "fix");
        }
    }
}
