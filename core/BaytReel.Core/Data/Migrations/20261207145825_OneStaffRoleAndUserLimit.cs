using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class OneStaffRoleAndUserLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "max_users",
                schema: "core",
                table: "agencies",
                type: "integer",
                nullable: true);

            // Agencies have one role (architecture §4.2): every member is staff. Viewer is only a support view.
            migrationBuilder.Sql("UPDATE core.memberships SET role = 'Staff' WHERE role <> 'Staff';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The earlier roles aren't kept; everyone goes back as an owner, who could do everything.
            migrationBuilder.Sql("UPDATE core.memberships SET role = 'Owner' WHERE role = 'Staff';");

            migrationBuilder.DropColumn(
                name: "max_users",
                schema: "core",
                table: "agencies");
        }
    }
}
