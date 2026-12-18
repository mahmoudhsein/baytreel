using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AssistantDbContext))]
    [Migration("20261218120000_LeadFirstMessageTemplate")]
    public partial class LeadFirstMessageTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(name: "whats_app_consent_at", schema: "assistant", table: "leads", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "whats_app_consent_by_user_id", schema: "assistant", table: "leads", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<bool>(name: "is_template", schema: "assistant", table: "lead_messages", type: "boolean", nullable: false, defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "whats_app_consent_at", schema: "assistant", table: "leads");
            migrationBuilder.DropColumn(name: "whats_app_consent_by_user_id", schema: "assistant", table: "leads");
            migrationBuilder.DropColumn(name: "is_template", schema: "assistant", table: "lead_messages");
        }
    }
}
