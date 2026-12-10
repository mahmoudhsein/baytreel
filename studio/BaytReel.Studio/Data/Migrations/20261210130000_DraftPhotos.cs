using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class DraftPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "draft_photos",
                schema: "studio",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position = table.Column<int>(type: "integer", nullable: false),
                    storage_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    content_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_draft_photos", x => x.id);
                    table.UniqueConstraint("ak_draft_photos_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_draft_photos_agency_id_draft_id_position",
                schema: "studio",
                table: "draft_photos",
                columns: new[] { "agency_id", "draft_id", "position" });

            migrationBuilder.Sql(Rls.TenantTable("studio", "draft_photos"));
            migrationBuilder.Sql("""
                ALTER TABLE studio.draft_photos ADD CONSTRAINT fk_draft_photos_drafts_agency_id_draft_id
                    FOREIGN KEY (agency_id, draft_id) REFERENCES studio.drafts (agency_id, id) ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "draft_photos",
                schema: "studio");
        }
    }
}
