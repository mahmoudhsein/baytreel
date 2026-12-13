using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Fix.Data.Migrations
{
    /// <inheritdoc />
    public partial class SecondRoundReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "candidates",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "recheck_batch_id",
                schema: "fix",
                table: "ai_review_runs",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "recheck_changed",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "recheck_dropped",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "recheck_kept",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "round",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "second_agreed",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "second_batch_id",
                schema: "fix",
                table: "ai_review_runs",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "second_removed",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "second_unjudged",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "second_unsure",
                schema: "fix",
                table: "ai_review_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "candidates",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "recheck_batch_id",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "recheck_changed",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "recheck_dropped",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "recheck_kept",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "round",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "second_agreed",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "second_batch_id",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "second_removed",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "second_unjudged",
                schema: "fix",
                table: "ai_review_runs");

            migrationBuilder.DropColumn(
                name: "second_unsure",
                schema: "fix",
                table: "ai_review_runs");
        }
    }
}
