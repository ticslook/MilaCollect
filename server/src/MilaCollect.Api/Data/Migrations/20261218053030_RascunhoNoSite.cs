using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MilaCollect.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RascunhoNoSite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DraftJson",
                table: "Forms",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DraftUpdatedAt",
                table: "Forms",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DraftJson",
                table: "Forms");

            migrationBuilder.DropColumn(
                name: "DraftUpdatedAt",
                table: "Forms");
        }
    }
}
