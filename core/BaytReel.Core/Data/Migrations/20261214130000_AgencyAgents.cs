using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(CoreDbContext))]
    [Migration("20261214130000_AgencyAgents")]
    public partial class AgencyAgents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "agents_json", schema: "core", table: "agency_profiles", type: "jsonb", nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "alert_phone", schema: "core", table: "agency_profiles", type: "character varying(20)", maxLength: 20, nullable: true);
            migrationBuilder.AddColumn<bool>(name: "alert_phone_opted_out", schema: "core", table: "agency_profiles", type: "boolean", nullable: false, defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "agents_json", schema: "core", table: "agency_profiles");
            migrationBuilder.DropColumn(name: "alert_phone", schema: "core", table: "agency_profiles");
            migrationBuilder.DropColumn(name: "alert_phone_opted_out", schema: "core", table: "agency_profiles");
        }
    }
}
