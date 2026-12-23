using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class SocialPostListing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "draft_id",
                schema: "studio",
                table: "social_posts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "listing_id",
                schema: "studio",
                table: "social_posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_social_posts_agency_id_listing_id_created_at",
                schema: "studio",
                table: "social_posts",
                columns: new[] { "agency_id", "listing_id", "created_at" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_social_posts_one_source",
                schema: "studio",
                table: "social_posts",
                sql: "(draft_id IS NULL) <> (listing_id IS NULL)");

            // A post made from a synced listing goes with the listing.
            migrationBuilder.Sql("""
                ALTER TABLE studio.social_posts ADD CONSTRAINT fk_social_posts_listings_agency_id_listing_id
                    FOREIGN KEY (agency_id, listing_id) REFERENCES core.listings (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM studio.social_posts WHERE draft_id IS NULL;");
            migrationBuilder.Sql("ALTER TABLE studio.social_posts DROP CONSTRAINT fk_social_posts_listings_agency_id_listing_id;");

            migrationBuilder.DropIndex(
                name: "ix_social_posts_agency_id_listing_id_created_at",
                schema: "studio",
                table: "social_posts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_social_posts_one_source",
                schema: "studio",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "listing_id",
                schema: "studio",
                table: "social_posts");

            migrationBuilder.AlterColumn<Guid>(
                name: "draft_id",
                schema: "studio",
                table: "social_posts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
