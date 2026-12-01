using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class RawPageRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "raw_pages_deleted_at",
                schema: "core",
                table: "sync_runs",
                type: "timestamp with time zone",
                nullable: true);

            // Raw scraped pages are deleted 30 days after their run (RawPageCleanup). Platform schedule, daily at 01:30 UTC.
            migrationBuilder.Sql("""
                INSERT INTO core.schedules (id, agency_id, name, job_type, payload, priority, interval, next_run_at, enabled)
                VALUES (gen_random_uuid(), NULL, 'core.delete_raw_pages', 'core.delete_raw_pages', '{}', 90, interval '1 day',
                        date_trunc('day', now()) + interval '1 day' + interval '90 minutes', true);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM core.schedules WHERE agency_id IS NULL AND name = 'core.delete_raw_pages';");

            migrationBuilder.DropColumn(
                name: "raw_pages_deleted_at",
                schema: "core",
                table: "sync_runs");
        }
    }
}
