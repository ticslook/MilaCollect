using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MilaCollect.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SincronizacaoFormUnico : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Forms_OwnerId_ClientFormId",
                table: "Forms");

            migrationBuilder.CreateIndex(
                name: "IX_Forms_OwnerId_ClientFormId",
                table: "Forms",
                columns: new[] { "OwnerId", "ClientFormId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Forms_OwnerId_ClientFormId",
                table: "Forms");

            migrationBuilder.CreateIndex(
                name: "IX_Forms_OwnerId_ClientFormId",
                table: "Forms",
                columns: new[] { "OwnerId", "ClientFormId" });
        }
    }
}
