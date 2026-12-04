using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AgencyOutdatedAfterMonths : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "outdated_after_months",
                schema: "core",
                table: "agency_profiles",
                type: "integer",
                nullable: false,
                defaultValue: 6); // existing agencies get the default (AgencyProfile.DefaultOutdatedAfterMonths)
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "outdated_after_months",
                schema: "core",
                table: "agency_profiles");
        }
    }
}
