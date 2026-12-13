using BaytReel.Core.Data;
﻿using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    public partial class LeadOwnerSettingsWhatsApp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                schema: "assistant",
                table: "leads",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<bool>(
                name: "auto_reply_pending",
                schema: "assistant",
                table: "leads",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "follow_up_on",
                schema: "assistant",
                table: "leads",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "handed_off",
                schema: "assistant",
                table: "leads",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "opted_out",
                schema: "assistant",
                table: "leads",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "owner_user_id",
                schema: "assistant",
                table: "leads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                schema: "assistant",
                table: "lead_messages",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<bool>(
                name: "automated",
                schema: "assistant",
                table: "lead_messages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                schema: "assistant",
                table: "lead_messages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "send_error",
                schema: "assistant",
                table: "lead_messages",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "assistant_settings",
                schema: "assistant",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    greeting = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    signoff = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reply_language = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    office_hours_json = table.Column<string>(type: "jsonb", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    out_of_hours_en = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    out_of_hours_ar = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    handoff_en = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    handoff_ar = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    auto_reply = table.Column<bool>(type: "boolean", nullable: false),
                    agent_codes_json = table.Column<string>(type: "jsonb", nullable: false),
                    area_rules_json = table.Column<string>(type: "jsonb", nullable: false),
                    round_robin = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assistant_settings", x => x.agency_id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_accounts",
                schema: "assistant",
                columns: table => new
                {
                    agency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    phone_number_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    business_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    access_token_protected = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    app_secret_protected = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    verify_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    webhook_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    webhook_verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_inbound_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_accounts", x => x.agency_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_lead_messages_agency_id_external_id",
                schema: "assistant",
                table: "lead_messages",
                columns: new[] { "agency_id", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL");
        
            migrationBuilder.Sql(Rls.TenantTable("assistant", "assistant_settings"));
            migrationBuilder.Sql(Rls.TenantTable("assistant", "whatsapp_accounts"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assistant_settings",
                schema: "assistant");

            migrationBuilder.DropTable(
                name: "whatsapp_accounts",
                schema: "assistant");

            migrationBuilder.DropIndex(
                name: "ix_lead_messages_agency_id_external_id",
                schema: "assistant",
                table: "lead_messages");

            migrationBuilder.DropColumn(
                name: "auto_reply_pending",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "follow_up_on",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "handed_off",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "opted_out",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "owner_user_id",
                schema: "assistant",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "automated",
                schema: "assistant",
                table: "lead_messages");

            migrationBuilder.DropColumn(
                name: "external_id",
                schema: "assistant",
                table: "lead_messages");

            migrationBuilder.DropColumn(
                name: "send_error",
                schema: "assistant",
                table: "lead_messages");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                schema: "assistant",
                table: "leads",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                schema: "assistant",
                table: "lead_messages",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
