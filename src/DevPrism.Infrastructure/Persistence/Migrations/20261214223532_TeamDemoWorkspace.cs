using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeamDemoWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceUserId",
                table: "project_chat_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "workspace_users",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    CanManageWorkstation = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "feature_comments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feature_comments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_feature_comments_features_ProjectId_FeatureId",
                        columns: x => new { x.ProjectId, x.FeatureId },
                        principalTable: "features",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_feature_comments_workspace_users_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "workspace_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_memberships",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CanManageProject = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_memberships", x => new { x.ProjectId, x.UserId });
                    table.ForeignKey(
                        name: "FK_project_memberships_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_memberships_workspace_users_UserId",
                        column: x => x.UserId,
                        principalTable: "workspace_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rating_conflict_reviews",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReviewerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rating_conflict_reviews", x => new { x.ProjectId, x.FeatureId, x.Fingerprint });
                    table.ForeignKey(
                        name: "FK_rating_conflict_reviews_features_ProjectId_FeatureId",
                        columns: x => new { x.ProjectId, x.FeatureId },
                        principalTable: "features",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_rating_conflict_reviews_workspace_users_ReviewerId",
                        column: x => x.ReviewerId,
                        principalTable: "workspace_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_feature_comments_AuthorId",
                table: "feature_comments",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_feature_comments_ProjectId_FeatureId_CreatedAt_Id",
                table: "feature_comments",
                columns: new[] { "ProjectId", "FeatureId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_project_memberships_UserId",
                table: "project_memberships",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_rating_conflict_reviews_ReviewerId",
                table: "rating_conflict_reviews",
                column: "ReviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_workspace_users_Email",
                table: "workspace_users",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feature_comments");

            migrationBuilder.DropTable(
                name: "project_memberships");

            migrationBuilder.DropTable(
                name: "rating_conflict_reviews");

            migrationBuilder.DropTable(
                name: "workspace_users");

            migrationBuilder.DropColumn(
                name: "WorkspaceUserId",
                table: "project_chat_sessions");
        }
    }
}
