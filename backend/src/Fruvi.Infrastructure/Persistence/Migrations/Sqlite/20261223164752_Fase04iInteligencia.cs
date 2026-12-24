using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class Fase04iInteligencia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AbcCuts",
                table: "CommercialPolicies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AnalyticsMinOrders",
                table: "CommercialPolicies",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MarketBands",
                table: "CommercialPolicies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MarketMinStores",
                table: "CommercialPolicies",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RadarDecisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    UntilUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DetailJson = table.Column<string>(type: "TEXT", nullable: false),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    By = table.Column<string>(type: "TEXT", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadarDecisions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadarDecisions_Key_Id",
                table: "RadarDecisions",
                columns: new[] { "Key", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RadarDecisions_UntilUtc",
                table: "RadarDecisions",
                column: "UntilUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadarDecisions");

            migrationBuilder.DropColumn(
                name: "AbcCuts",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "AnalyticsMinOrders",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "MarketBands",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "MarketMinStores",
                table: "CommercialPolicies");
        }
    }
}
