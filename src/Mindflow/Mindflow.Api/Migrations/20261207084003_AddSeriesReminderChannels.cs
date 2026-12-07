using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mindflow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddSeriesReminderChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "reminder_channels",
                table: "task_recurrences",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "reminder_time",
                table: "task_recurrences",
                type: "time without time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reminder_channels",
                table: "task_recurrences");

            migrationBuilder.DropColumn(
                name: "reminder_time",
                table: "task_recurrences");
        }
    }
}
