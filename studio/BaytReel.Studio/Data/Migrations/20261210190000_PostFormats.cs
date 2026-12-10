using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BaytReel.Studio.Data.Migrations
{
    /// <inheritdoc />
    public partial class PostFormats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "facebook_ar",
                schema: "studio",
                table: "social_posts",
                type: "character varying(2200)",
                maxLength: 2200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "facebook_en",
                schema: "studio",
                table: "social_posts",
                type: "character varying(2200)",
                maxLength: 2200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "formats",
                schema: "studio",
                table: "social_posts",
                type: "character varying(80)",
                maxLength: 80,
                nullable: false,
                defaultValue: "instagram_post");

            migrationBuilder.AddColumn<string>(
                name: "story_ar",
                schema: "studio",
                table: "social_posts",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "story_en",
                schema: "studio",
                table: "social_posts",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "facebook_ar", schema: "studio", table: "social_posts");
            migrationBuilder.DropColumn(name: "facebook_en", schema: "studio", table: "social_posts");
            migrationBuilder.DropColumn(name: "formats", schema: "studio", table: "social_posts");
            migrationBuilder.DropColumn(name: "story_ar", schema: "studio", table: "social_posts");
            migrationBuilder.DropColumn(name: "story_en", schema: "studio", table: "social_posts");
        }
    }
}
