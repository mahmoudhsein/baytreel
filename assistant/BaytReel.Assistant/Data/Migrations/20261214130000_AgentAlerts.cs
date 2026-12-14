using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AssistantDbContext))]
    [Migration("20261214130000_AgentAlerts")]
    public partial class AgentAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(name: "agent_alert_at", schema: "assistant", table: "leads", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<string>(name: "agent_alert_name", schema: "assistant", table: "leads", type: "character varying(60)", maxLength: 60, nullable: true);
            migrationBuilder.AddColumn<string>(name: "agent_alert_status", schema: "assistant", table: "leads", type: "character varying(30)", maxLength: 30, nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "agent_alert_at", schema: "assistant", table: "leads");
            migrationBuilder.DropColumn(name: "agent_alert_name", schema: "assistant", table: "leads");
            migrationBuilder.DropColumn(name: "agent_alert_status", schema: "assistant", table: "leads");
        }
    }
}
