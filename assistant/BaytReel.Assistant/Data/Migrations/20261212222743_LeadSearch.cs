using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class LeadSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "search_error",
                schema: "assistant",
                table: "leads",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "search_state",
                schema: "assistant",
                table: "leads",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "wants_json",
                schema: "assistant",
                table: "leads",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "lead_matches",
                schema: "assistant",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lead_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lead_matches", x => x.id);
                    table.ForeignKey(
                        name: "fk_lead_matches_leads_agency_id_lead_id",
                        columns: x => new { x.agency_id, x.lead_id },
                        principalSchema: "assistant",
                        principalTable: "leads",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_lead_matches_agency_id_lead_id_position",
                schema: "assistant",
                table: "lead_matches",
                columns: new[] { "agency_id", "lead_id", "position" });

            migrationBuilder.Sql(Rls.TenantTable("assistant", "lead_matches"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lead_matches",
                schema: "assistant");

            migrationBuilder.DropColumn(
                name: "search_error",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "search_state",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "wants_json",
                schema: "assistant",
                table: "leads");
        }
    }
}
