using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProjectCodeAndCandidates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "code_rules",
                table: "projects",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "code_rules_revision",
                table: "projects",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Candidate",
                table: "feature_delivery_plans",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "code_rules",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "code_rules_revision",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "Candidate",
                table: "feature_delivery_plans");
        }
    }
}
