using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeamDeliveryWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "team_target_branch",
                table: "projects",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "features",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "team_feature_work",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_team_feature_work", x => new { x.ProjectId, x.FeatureId });
                    table.ForeignKey(
                        name: "FK_team_feature_work_features_ProjectId_FeatureId",
                        columns: x => new { x.ProjectId, x.FeatureId },
                        principalTable: "features",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "team_github_identities",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Login = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_team_github_identities", x => new { x.ProjectId, x.UserId });
                    table.ForeignKey(
                        name: "FK_team_github_identities_project_memberships_ProjectId_UserId",
                        columns: x => new { x.ProjectId, x.UserId },
                        principalTable: "project_memberships",
                        principalColumns: new[] { "ProjectId", "UserId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_team_github_identities_ProjectId_AccountId",
                table: "team_github_identities",
                columns: new[] { "ProjectId", "AccountId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "team_feature_work");

            migrationBuilder.DropTable(
                name: "team_github_identities");

            migrationBuilder.DropColumn(
                name: "team_target_branch",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "features");
        }
    }
}
