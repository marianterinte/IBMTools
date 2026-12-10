using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FeatureDeliveryWizard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "feature_delivery_plans",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FeatureId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    ApprovedPlan = table.Column<string>(type: "jsonb", nullable: true),
                    State = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Evidence = table.Column<string>(type: "jsonb", nullable: true),
                    Publication = table.Column<string>(type: "jsonb", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feature_delivery_plans", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_feature_delivery_plans_features_ProjectId_FeatureId",
                        columns: x => new { x.ProjectId, x.FeatureId },
                        principalTable: "features",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_feature_delivery_plans_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_feature_delivery_plans_ProjectId_FeatureId",
                table: "feature_delivery_plans",
                columns: new[] { "ProjectId", "FeatureId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_feature_delivery_plans_State_UpdatedAt",
                table: "feature_delivery_plans",
                columns: new[] { "State", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feature_delivery_plans");
        }
    }
}
