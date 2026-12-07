using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FeatureKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "features",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "feature");

            migrationBuilder.AddCheckConstraint(
                name: "ck_features_kind",
                table: "features",
                sql: "kind IN ('feature', 'user-story')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_features_kind",
                table: "features");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "features");
        }
    }
}
