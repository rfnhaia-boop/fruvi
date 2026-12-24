using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class Fase04iRegrasDaCasa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HouseRulesVersion",
                table: "AppConfigSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "MinOrderValue",
                table: "AppConfigSettings",
                type: "TEXT",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HouseRulesVersion",
                table: "AppConfigSettings");

            migrationBuilder.DropColumn(
                name: "MinOrderValue",
                table: "AppConfigSettings");
        }
    }
}
