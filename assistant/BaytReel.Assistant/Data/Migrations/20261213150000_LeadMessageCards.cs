using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AssistantDbContext))]
    [Migration("20261213150000_LeadMessageCards")]
    public partial class LeadMessageCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "button_url", schema: "assistant", table: "lead_messages", type: "character varying(1000)", maxLength: 1000, nullable: true);
            migrationBuilder.AddColumn<string>(name: "button_label", schema: "assistant", table: "lead_messages", type: "character varying(40)", maxLength: 40, nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "button_url", schema: "assistant", table: "lead_messages");
            migrationBuilder.DropColumn(name: "button_label", schema: "assistant", table: "lead_messages");
        }
    }
}
