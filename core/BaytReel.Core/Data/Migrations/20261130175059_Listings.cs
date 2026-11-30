using System;
using System.Collections.Generic;
using System.Text.Json;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Listings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "listing_sources",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    vertical = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    config = table.Column<string>(type: "jsonb", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_sources", x => x.id);
                    table.UniqueConstraint("ak_listing_sources_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "listings",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vertical = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    @ref = table.Column<string>(name: "ref", type: "character varying(40)", maxLength: 40, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    deal_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    category = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    description = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    price_amount = table.Column<long>(type: "bigint", nullable: true),
                    price_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    price_period = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    attributes = table.Column<string>(type: "jsonb", nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listings", x => x.id);
                    table.UniqueConstraint("ak_listings_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "listing_photos",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    source_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    storage_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_photos", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_photos_listings_agency_id_listing_id",
                        columns: x => new { x.agency_id, x.listing_id },
                        principalSchema: "core",
                        principalTable: "listings",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "listing_versions",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    before = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    after = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    changed_fields = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_versions_listings_agency_id_listing_id",
                        columns: x => new { x.agency_id, x.listing_id },
                        principalSchema: "core",
                        principalTable: "listings",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "source_listings",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    raw_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    missing_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    missed_complete_runs = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_source_listings", x => x.id);
                    table.ForeignKey(
                        name: "fk_source_listings_listing_sources_agency_id_source_id",
                        columns: x => new { x.agency_id, x.source_id },
                        principalSchema: "core",
                        principalTable: "listing_sources",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_source_listings_listings_agency_id_listing_id",
                        columns: x => new { x.agency_id, x.listing_id },
                        principalSchema: "core",
                        principalTable: "listings",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_photos_agency_id_listing_id_position",
                schema: "core",
                table: "listing_photos",
                columns: new[] { "agency_id", "listing_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_sources_agency_id_name",
                schema: "core",
                table: "listing_sources",
                columns: new[] { "agency_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_listing_versions_agency_id_listing_id_changed_at",
                schema: "core",
                table: "listing_versions",
                columns: new[] { "agency_id", "listing_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_listings_agency_id_ref",
                schema: "core",
                table: "listings",
                columns: new[] { "agency_id", "ref" });

            migrationBuilder.CreateIndex(
                name: "ix_listings_agency_id_status",
                schema: "core",
                table: "listings",
                columns: new[] { "agency_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_source_listings_agency_id_listing_id",
                schema: "core",
                table: "source_listings",
                columns: new[] { "agency_id", "listing_id" });

            migrationBuilder.CreateIndex(
                name: "ix_source_listings_agency_id_source_id_external_id",
                schema: "core",
                table: "source_listings",
                columns: new[] { "agency_id", "source_id", "external_id" },
                unique: true);

            // Row-level security (architecture §4.1). Listings change only through the sync and
            // reviewed proposals, which run as the app role for the agency.
            migrationBuilder.Sql(Rls.TenantTable("core", "listing_sources"));
            migrationBuilder.Sql(Rls.TenantTable("core", "listings"));
            migrationBuilder.Sql(Rls.TenantTable("core", "listing_photos"));
            migrationBuilder.Sql(Rls.TenantTable("core", "source_listings"));
            migrationBuilder.Sql(Rls.TenantTable("core", "listing_versions", appPrivileges: "SELECT, INSERT"));

            // Hot filter fields of the real-estate vertical (validated as integers before they are stored).
            migrationBuilder.Sql("""
                CREATE INDEX ix_listings_bedrooms ON core.listings (agency_id, ((attributes->>'bedrooms')::int)) WHERE attributes ? 'bedrooms';
                CREATE INDEX ix_listings_size_sqm ON core.listings (agency_id, ((attributes->>'size_sqm')::int)) WHERE attributes ? 'size_sqm';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_photos",
                schema: "core");

            migrationBuilder.DropTable(
                name: "listing_versions",
                schema: "core");

            migrationBuilder.DropTable(
                name: "source_listings",
                schema: "core");

            migrationBuilder.DropTable(
                name: "listing_sources",
                schema: "core");

            migrationBuilder.DropTable(
                name: "listings",
                schema: "core");
        }
    }
}
