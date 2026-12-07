using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevPrism.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatPlanReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "chat_plan_receipts",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_version = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_plan_receipts", x => new { x.project_id, x.session_id, x.plan_version });
                    table.ForeignKey(
                        name: "FK_chat_plan_receipts_features_project_id_feature_id",
                        columns: x => new { x.project_id, x.feature_id },
                        principalTable: "features",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_chat_plan_receipts_project_chat_turns_project_id_session_id~",
                        columns: x => new { x.project_id, x.session_id, x.plan_version },
                        principalTable: "project_chat_turns",
                        principalColumns: new[] { "project_id", "session_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chat_plan_receipts_project_id_feature_id",
                table: "chat_plan_receipts",
                columns: new[] { "project_id", "feature_id" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_plan_receipts_project_id_session_id_plan_id",
                table: "chat_plan_receipts",
                columns: new[] { "project_id", "session_id", "plan_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chat_plan_receipts");
        }
    }
}
