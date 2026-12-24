using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Postgres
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
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AnalyticsMinOrders",
                table: "CommercialPolicies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MarketBands",
                table: "CommercialPolicies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MarketMinStores",
                table: "CommercialPolicies",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RadarDecisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Fingerprint = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    UntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DetailJson = table.Column<string>(type: "text", nullable: false),
                    PolicyVersion = table.Column<int>(type: "integer", nullable: false),
                    By = table.Column<string>(type: "text", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
