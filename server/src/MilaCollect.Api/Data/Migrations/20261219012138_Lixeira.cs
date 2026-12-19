using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MilaCollect.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Lixeira : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Forms",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Forms_DeletedAt",
                table: "Forms",
                column: "DeletedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Forms_DeletedAt",
                table: "Forms");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Forms");
        }
    }
}
