using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mindflow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddNoteSpace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "space_id",
                table: "notes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notes_space_id",
                table: "notes",
                column: "space_id");

            migrationBuilder.AddForeignKey(
                name: "fk_notes_spaces_space_id",
                table: "notes",
                column: "space_id",
                principalTable: "spaces",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_notes_spaces_space_id",
                table: "notes");

            migrationBuilder.DropIndex(
                name: "ix_notes_space_id",
                table: "notes");

            migrationBuilder.DropColumn(
                name: "space_id",
                table: "notes");
        }
    }
}
