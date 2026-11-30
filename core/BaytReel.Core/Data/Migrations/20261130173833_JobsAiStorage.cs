using System;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class JobsAiStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_calls",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    product = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    task = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    batch = table.Column<bool>(type: "boolean", nullable: false),
                    urgency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cache_read_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cache_write_tokens = table.Column<long>(type: "bigint", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    estimated_cost_usd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    cost_usd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    error_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    related_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    related_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_calls", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: true),
                    type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    run_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    locked_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "schedules",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    job_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    interval = table.Column<TimeSpan>(type: "interval", nullable: false),
                    next_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    last_enqueued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedules", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_calls_agency_id_created_at",
                schema: "core",
                table: "ai_calls",
                columns: new[] { "agency_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_queued",
                schema: "core",
                table: "jobs",
                columns: new[] { "priority", "run_after" },
                filter: "status = 'Queued'");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_running_agency",
                schema: "core",
                table: "jobs",
                column: "agency_id",
                filter: "status = 'Running'");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_status_finished_at",
                schema: "core",
                table: "jobs",
                columns: new[] { "status", "finished_at" });

            migrationBuilder.CreateIndex(
                name: "ux_jobs_idempotency",
                schema: "core",
                table: "jobs",
                columns: new[] { "agency_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_schedules_agency_id_name",
                schema: "core",
                table: "schedules",
                columns: new[] { "agency_id", "name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_schedules_next_run_at",
                schema: "core",
                table: "schedules",
                column: "next_run_at",
                filter: "enabled");

            // Row-level security (architecture §4.1). Jobs: the app role enqueues and reads its agency's
            // jobs; claiming and status changes are platform work (the worker).
            migrationBuilder.Sql(Rls.TenantTable("core", "jobs", appPrivileges: "SELECT, INSERT"));
            migrationBuilder.Sql(Rls.TenantTable("core", "schedules", appPrivileges: "SELECT"));
            migrationBuilder.Sql(Rls.TenantTable("core", "ai_calls", appPrivileges: "SELECT, INSERT"));

            // Finished jobs older than a week (ArchiveJobsHandler). Platform only.
            migrationBuilder.Sql("""
                CREATE TABLE core.jobs_archive (LIKE core.jobs INCLUDING DEFAULTS);
                ALTER TABLE core.jobs_archive ADD PRIMARY KEY (id);
                CREATE INDEX ix_jobs_archive_agency_id_finished_at ON core.jobs_archive (agency_id, finished_at);
                """);
            migrationBuilder.Sql(Rls.PlatformTable("core", "jobs_archive"));

            migrationBuilder.Sql("""
                INSERT INTO core.schedules (id, agency_id, name, job_type, payload, priority, interval, next_run_at, enabled)
                VALUES (gen_random_uuid(), NULL, 'core.archive_jobs', 'core.archive_jobs', '{}', 90, interval '1 day',
                        date_trunc('day', now()) + interval '1 day' + interval '1 hour', true);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS core.jobs_archive;");

            migrationBuilder.DropTable(
                name: "ai_calls",
                schema: "core");

            migrationBuilder.DropTable(
                name: "jobs",
                schema: "core");

            migrationBuilder.DropTable(
                name: "schedules",
                schema: "core");
        }
    }
}
