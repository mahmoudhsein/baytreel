using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "assistant");

            migrationBuilder.CreateTable(
                name: "leads",
                schema: "assistant",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    number = table.Column<int>(type: "integer", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_leads", x => x.id);
                    table.UniqueConstraint("ak_leads_agency_id_id", x => new { x.agency_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "lead_messages",
                schema: "assistant",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lead_id = table.Column<Guid>(type: "uuid", nullable: false),
                    side = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lead_messages", x => x.id);
                    table.ForeignKey(
                        name: "fk_lead_messages_leads_agency_id_lead_id",
                        columns: x => new { x.agency_id, x.lead_id },
                        principalSchema: "assistant",
                        principalTable: "leads",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_lead_messages_agency_id_lead_id_created_at",
                schema: "assistant",
                table: "lead_messages",
                columns: new[] { "agency_id", "lead_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_leads_agency_id_number",
                schema: "assistant",
                table: "leads",
                columns: new[] { "agency_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_leads_agency_id_status_last_activity_at",
                schema: "assistant",
                table: "leads",
                columns: new[] { "agency_id", "status", "last_activity_at" });

            migrationBuilder.Sql(Rls.SchemaSetup("assistant"));
            migrationBuilder.Sql(Rls.TenantTable("assistant", "leads"));
            migrationBuilder.Sql(Rls.TenantTable("assistant", "lead_messages"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lead_messages",
                schema: "assistant");

            migrationBuilder.DropTable(
                name: "leads",
                schema: "assistant");
        }
    }
}
