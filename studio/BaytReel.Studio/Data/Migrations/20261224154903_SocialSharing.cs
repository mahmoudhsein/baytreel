using System;
using System.Collections.Generic;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class SocialSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_publications",
                schema: "studio",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    account_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    zernio_account_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    caption = table.Column<string>(type: "character varying(2200)", maxLength: 2200, nullable: false),
                    image_keys = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    zernio_post_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    published_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    error = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    error_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_social_publications", x => x.id);
                    table.UniqueConstraint("ak_social_publications_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "social_webhook_events",
                schema: "studio",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    @event = table.Column<string>(name: "event", type: "character varying(60)", maxLength: 60, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_social_webhook_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "zernio_profiles",
                schema: "studio",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    zernio_profile_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    external_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_zernio_profiles", x => x.agency_id);
                });

            migrationBuilder.CreateTable(
                name: "zernio_social_accounts",
                schema: "studio",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    zernio_account_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    username = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    needs_reconnect = table.Column<bool>(type: "boolean", nullable: false),
                    connected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_zernio_social_accounts", x => x.id);
                    table.UniqueConstraint("ak_zernio_social_accounts_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_social_publications_agency_id_post_id_created_at",
                schema: "studio",
                table: "social_publications",
                columns: new[] { "agency_id", "post_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_social_publications_agency_id_zernio_post_id",
                schema: "studio",
                table: "social_publications",
                columns: new[] { "agency_id", "zernio_post_id" });

            migrationBuilder.CreateIndex(
                name: "ix_social_webhook_events_agency_id_event_id",
                schema: "studio",
                table: "social_webhook_events",
                columns: new[] { "agency_id", "event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_zernio_social_accounts_agency_id_zernio_account_id",
                schema: "studio",
                table: "zernio_social_accounts",
                columns: new[] { "agency_id", "zernio_account_id" },
                unique: true);

            foreach (var table in new[] { "zernio_profiles", "zernio_social_accounts", "social_publications", "social_webhook_events" })
            {
                migrationBuilder.Sql(Rls.TenantTable("studio", table));
            }

            // A post's shares go with the post.
            migrationBuilder.Sql("""
                ALTER TABLE studio.social_publications ADD CONSTRAINT fk_social_publications_social_posts_agency_id_post_id
                    FOREIGN KEY (agency_id, post_id) REFERENCES studio.social_posts (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_publications",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "social_webhook_events",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "zernio_profiles",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "zernio_social_accounts",
                schema: "studio");
        }
    }
}
