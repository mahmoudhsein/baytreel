using System;
using System.Collections.Generic;
using System.Text.Json;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "core");

            migrationBuilder.CreateTable(
                name: "agencies",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agencies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audit_log",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    by_platform_admin = table.Column<bool>(type: "boolean", nullable: false),
                    action = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    entity_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    before = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    after = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "otp_codes",
                schema: "core",
                columns: table => new
                {
                    phone_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    send_window_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sends_in_window = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_otp_codes", x => x.phone_number);
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    phone_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_sign_in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "agency_products",
                schema: "core",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    plan = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    limits = table.Column<Dictionary<string, decimal>>(type: "jsonb", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agency_products", x => new { x.agency_id, x.product });
                    table.ForeignKey(
                        name: "fk_agency_products_agencies_agency_id",
                        column: x => x.agency_id,
                        principalSchema: "core",
                        principalTable: "agencies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agency_profiles",
                schema: "core",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    display_name_en = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    display_name_ar = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    display_name_fr = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    logo_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    primary_color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    website = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    office_phones = table.Column<List<string>>(type: "text[]", nullable: false),
                    whats_app_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    address_line = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ref_pattern = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agency_profiles", x => x.agency_id);
                    table.ForeignKey(
                        name: "fk_agency_profiles_agencies_agency_id",
                        column: x => x.agency_id,
                        principalSchema: "core",
                        principalTable: "agencies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "memberships",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    display_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_memberships", x => x.id);
                    table.UniqueConstraint("ak_memberships_agency_id_id", x => new { x.agency_id, x.id });
                    table.ForeignKey(
                        name: "fk_memberships_agencies_agency_id",
                        column: x => x.agency_id,
                        principalSchema: "core",
                        principalTable: "agencies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_memberships_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_agencies_slug",
                schema: "core",
                table: "agencies",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_agency_id_at",
                schema: "core",
                table: "audit_log",
                columns: new[] { "agency_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_memberships_agency_id_user_id",
                schema: "core",
                table: "memberships",
                columns: new[] { "agency_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_memberships_user_id",
                schema: "core",
                table: "memberships",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_phone_number",
                schema: "core",
                table: "users",
                column: "phone_number",
                unique: true);
        
            // Row-level security (architecture §4.1). The app role sees only the current agency;
            // the platform role sees everything. Neither owns the tables nor has BYPASSRLS.
            migrationBuilder.Sql(Rls.SchemaSetup("core"));

            // The agency itself: members see their agency's row; only platform code creates or changes agencies.
            migrationBuilder.Sql(Rls.TenantTable("core", "agencies", appPrivileges: "SELECT", tenantColumn: "id"));
            migrationBuilder.Sql(Rls.TenantTable("core", "agency_profiles"));
            // Products and plans are set by platform admins only.
            migrationBuilder.Sql(Rls.TenantTable("core", "agency_products", appPrivileges: "SELECT"));
            migrationBuilder.Sql(Rls.TenantTable("core", "memberships"));
            // The audit log is append-only for the app.
            migrationBuilder.Sql(Rls.TenantTable("core", "audit_log", appPrivileges: "SELECT, INSERT"));

            // Users are global: the app role may read the users who are members of the current agency.
            migrationBuilder.Sql("""
                ALTER TABLE core.users ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_members ON core.users FOR SELECT TO baytreel_app
                    USING (EXISTS (SELECT 1 FROM core.memberships m WHERE m.user_id = users.id AND m.agency_id = core.current_agency_id()));
                CREATE POLICY platform_all ON core.users TO baytreel_platform USING (true) WITH CHECK (true);
                GRANT SELECT ON core.users TO baytreel_app;
                GRANT SELECT, INSERT, UPDATE, DELETE ON core.users TO baytreel_platform;
                """);

            migrationBuilder.Sql(Rls.PlatformTable("core", "otp_codes"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS core.current_agency_id();");
            migrationBuilder.DropTable(
                name: "agency_products",
                schema: "core");

            migrationBuilder.DropTable(
                name: "agency_profiles",
                schema: "core");

            migrationBuilder.DropTable(
                name: "audit_log",
                schema: "core");

            migrationBuilder.DropTable(
                name: "memberships",
                schema: "core");

            migrationBuilder.DropTable(
                name: "otp_codes",
                schema: "core");

            migrationBuilder.DropTable(
                name: "agencies",
                schema: "core");

            migrationBuilder.DropTable(
                name: "users",
                schema: "core");
        }
    }
}
