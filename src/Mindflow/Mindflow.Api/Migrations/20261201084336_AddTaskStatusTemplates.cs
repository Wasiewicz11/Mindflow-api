using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mindflow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskStatusTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "status_option_id",
                table: "tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "task_status_template_id",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "task_status_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_status_templates", x => x.id);
                    table.ForeignKey(
                        name: "fk_task_status_templates_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "task_status_options",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_status_options", x => x.id);
                    table.ForeignKey(
                        name: "fk_task_status_options_task_status_templates_template_id",
                        column: x => x.template_id,
                        principalTable: "task_status_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tasks_status_option_id",
                table: "tasks",
                column: "status_option_id");

            migrationBuilder.CreateIndex(
                name: "ix_projects_task_status_template_id",
                table: "projects",
                column: "task_status_template_id");

            migrationBuilder.CreateIndex(
                name: "ix_task_status_options_template_id_sort_order",
                table: "task_status_options",
                columns: new[] { "template_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_task_status_templates_user_id",
                table: "task_status_templates",
                column: "user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_projects_task_status_templates_task_status_template_id",
                table: "projects",
                column: "task_status_template_id",
                principalTable: "task_status_templates",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_tasks_task_status_options_status_option_id",
                table: "tasks",
                column: "status_option_id",
                principalTable: "task_status_options",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_projects_task_status_templates_task_status_template_id",
                table: "projects");

            migrationBuilder.DropForeignKey(
                name: "fk_tasks_task_status_options_status_option_id",
                table: "tasks");

            migrationBuilder.DropTable(
                name: "task_status_options");

            migrationBuilder.DropTable(
                name: "task_status_templates");

            migrationBuilder.DropIndex(
                name: "ix_tasks_status_option_id",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "ix_projects_task_status_template_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "status_option_id",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "task_status_template_id",
                table: "projects");
        }
    }
}
