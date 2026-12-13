using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Assistant.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AssistantDbContext))]
    [Migration("20261213120000_WhatsAppWebhookDiagnostics")]
    public partial class WhatsAppWebhookDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_webhook_at",
                schema: "assistant",
                table: "whatsapp_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_webhook_result",
                schema: "assistant",
                table: "whatsapp_accounts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "last_webhook_at", schema: "assistant", table: "whatsapp_accounts");
            migrationBuilder.DropColumn(name: "last_webhook_result", schema: "assistant", table: "whatsapp_accounts");
        }
    }
}
