using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Postgres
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
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "MinOrderValue",
                table: "AppConfigSettings",
                type: "numeric(10,2)",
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
