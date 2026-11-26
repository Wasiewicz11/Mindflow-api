using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mindflow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tasks_user_id_external_source_external_id",
                table: "tasks");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_tasks_user_id_deleted_at",
                table: "tasks",
                columns: new[] { "user_id", "deleted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_tasks_user_id_external_source_external_id",
                table: "tasks",
                columns: new[] { "user_id", "external_source", "external_id" },
                unique: true,
                filter: "external_source IS NOT NULL AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tasks_user_id_deleted_at",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "ix_tasks_user_id_external_source_external_id",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "tasks");

            migrationBuilder.CreateIndex(
                name: "ix_tasks_user_id_external_source_external_id",
                table: "tasks",
                columns: new[] { "user_id", "external_source", "external_id" },
                unique: true,
                filter: "external_source IS NOT NULL");
        }
    }
}
