using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(StudioDbContext))]
    [Migration("20261222120000_CreateListing")]
    public partial class CreateListing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Approve and Create listing are one step now; "approved" drafts are "ready".
            migrationBuilder.Sql("UPDATE studio.drafts SET status = 'Ready' WHERE status = 'Approved';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE studio.drafts SET status = 'Approved' WHERE status = 'Ready';");
        }
    }
}
