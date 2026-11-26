using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mindflow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectStatusTemplates : Migration
    {
        private const string StatusMapping =
            "(VALUES ('Active', 'W toku', '#3b82f6', 0), ('OnHold', 'Wstrzymany', '#f59e0b', 1), ('Done', 'Zakończony', '#22c55e', 2)) AS m (status, name, color, sort_order)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_status_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_status_templates", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_status_templates_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_status_options",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_status_options", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_status_options_project_status_templates_template_id",
                        column: x => x.template_id,
                        principalTable: "project_status_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_project_status_options_template_id_sort_order",
                table: "project_status_options",
                columns: new[] { "template_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_project_status_templates_user_id_default",
                table: "project_status_templates",
                column: "user_id",
                unique: true,
                filter: "is_default");

            migrationBuilder.CreateIndex(
                name: "ix_project_status_templates_user_id_name",
                table: "project_status_templates",
                columns: new[] { "user_id", "name" });

            migrationBuilder.AddColumn<Guid>(
                name: "status_template_id",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "status_id",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_name",
                table: "progress_entries",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_color",
                table: "progress_entries",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.Sql($"""
                INSERT INTO project_status_templates (id, user_id, name, is_default, created_at)
                SELECT gen_random_uuid(), u.id, 'Domyślny', TRUE, now()
                FROM users u;

                INSERT INTO project_status_options (id, template_id, name, color, sort_order)
                SELECT gen_random_uuid(), t.id, m.name, m.color, m.sort_order
                FROM project_status_templates t
                CROSS JOIN {StatusMapping}
                WHERE t.is_default;

                UPDATE projects p
                SET status_template_id = t.id
                FROM project_status_templates t
                WHERE t.user_id = p.user_id AND t.is_default;

                UPDATE projects p
                SET status_id = o.id
                FROM project_status_options o, {StatusMapping}
                WHERE p.status = m.status AND o.template_id = p.status_template_id AND o.name = m.name;

                UPDATE progress_entries e
                SET status_name = m.name, status_color = m.color
                FROM {StatusMapping}
                WHERE e.status = m.status;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "status_template_id",
                table: "projects",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_projects_status_id",
                table: "projects",
                column: "status_id");

            migrationBuilder.CreateIndex(
                name: "ix_projects_status_template_id",
                table: "projects",
                column: "status_template_id");

            migrationBuilder.AddForeignKey(
                name: "fk_projects_project_status_options_status_id",
                table: "projects",
                column: "status_id",
                principalTable: "project_status_options",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_projects_project_status_templates_status_template_id",
                table: "projects",
                column: "status_template_id",
                principalTable: "project_status_templates",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropColumn(
                name: "status",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "status",
                table: "progress_entries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "projects",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "progress_entries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.Sql($"""
                UPDATE projects p
                SET status = m.status
                FROM project_status_options o, {StatusMapping}
                WHERE o.id = p.status_id AND lower(o.name) = lower(m.name);

                UPDATE progress_entries e
                SET status = m.status
                FROM {StatusMapping}
                WHERE lower(e.status_name) = lower(m.name);
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_projects_project_status_options_status_id",
                table: "projects");

            migrationBuilder.DropForeignKey(
                name: "fk_projects_project_status_templates_status_template_id",
                table: "projects");

            migrationBuilder.DropIndex(
                name: "ix_projects_status_id",
                table: "projects");

            migrationBuilder.DropIndex(
                name: "ix_projects_status_template_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "status_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "status_template_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "status_color",
                table: "progress_entries");

            migrationBuilder.DropColumn(
                name: "status_name",
                table: "progress_entries");

            migrationBuilder.DropTable(
                name: "project_status_options");

            migrationBuilder.DropTable(
                name: "project_status_templates");
        }
    }
}
