using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class SocialPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_posts",
                schema: "studio",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    caption_en = table.Column<string>(type: "character varying(2200)", maxLength: 2200, nullable: true),
                    caption_ar = table.Column<string>(type: "character varying(2200)", maxLength: 2200, nullable: true),
                    cover_photo_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    writer_error = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    writer_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_social_posts", x => x.id);
                    table.UniqueConstraint("ak_social_posts_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_social_posts_agency_id_draft_id_created_at",
                schema: "studio",
                table: "social_posts",
                columns: new[] { "agency_id", "draft_id", "created_at" });

            migrationBuilder.Sql(Rls.TenantTable("studio", "social_posts"));
            migrationBuilder.Sql("""
                ALTER TABLE studio.social_posts ADD CONSTRAINT fk_social_posts_drafts_agency_id_draft_id
                    FOREIGN KEY (agency_id, draft_id) REFERENCES studio.drafts (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_posts",
                schema: "studio");
        }
    }
}
