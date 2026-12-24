using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class Fase04cPrecificacao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnforceContributionFloor",
                table: "CommercialPolicies",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "HealthBands",
                table: "CommercialPolicies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MarketValidityDays",
                table: "CommercialPolicies",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceRounding",
                table: "CommercialPolicies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MarketReferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Establishment = table.Column<string>(type: "TEXT", nullable: false),
                    Region = table.Column<string>(type: "TEXT", nullable: false),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    ProductName = table.Column<string>(type: "TEXT", nullable: false),
                    Variety = table.Column<string>(type: "TEXT", nullable: false),
                    Classification = table.Column<string>(type: "TEXT", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", nullable: false),
                    Quantity = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    Packaging = table.Column<string>(type: "TEXT", nullable: false),
                    Wholesale = table.Column<bool>(type: "INTEGER", nullable: false),
                    NormalPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    PromoPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    PromoCondition = table.Column<string>(type: "TEXT", nullable: false),
                    CollectedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ValidUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    Evidence = table.Column<string>(type: "TEXT", nullable: false),
                    Responsible = table.Column<string>(type: "TEXT", nullable: false),
                    Confidence = table.Column<string>(type: "TEXT", nullable: false),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketReferences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriceHistory",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    PreviousPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    NewPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    Cost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    By = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    Origin = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriceRecommendations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    ProductName = table.Column<string>(type: "TEXT", nullable: false),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    CurrentPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    ProposedPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    MinimumPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    MarginBeforePct = table.Column<decimal>(type: "TEXT", precision: 9, scale: 2, nullable: true),
                    MarginAfterPct = table.Column<decimal>(type: "TEXT", precision: 9, scale: 2, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    DetailJson = table.Column<string>(type: "TEXT", nullable: false),
                    Confidence = table.Column<string>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Rule = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DecidedBy = table.Column<string>(type: "TEXT", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DecisionNote = table.Column<string>(type: "TEXT", nullable: false),
                    PreviousPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    AppliedPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceRecommendations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PricingRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    ScopeKey = table.Column<string>(type: "TEXT", nullable: false),
                    Strategy = table.Column<string>(type: "TEXT", nullable: false),
                    SurchargePct = table.Column<decimal>(type: "TEXT", precision: 7, scale: 2, nullable: false),
                    MinContributionMarginPct = table.Column<decimal>(type: "TEXT", precision: 7, scale: 2, nullable: true),
                    ValidFrom = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ValidTo = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PricingRules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketReferences_ProductId",
                table: "MarketReferences",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceHistory_ProductId",
                table: "PriceHistory",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceRecommendations_Status_ProductId",
                table: "PriceRecommendations",
                columns: new[] { "Status", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_PricingRules_Scope_ScopeKey",
                table: "PricingRules",
                columns: new[] { "Scope", "ScopeKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketReferences");

            migrationBuilder.DropTable(
                name: "PriceHistory");

            migrationBuilder.DropTable(
                name: "PriceRecommendations");

            migrationBuilder.DropTable(
                name: "PricingRules");

            migrationBuilder.DropColumn(
                name: "EnforceContributionFloor",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "HealthBands",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "MarketValidityDays",
                table: "CommercialPolicies");

            migrationBuilder.DropColumn(
                name: "PriceRounding",
                table: "CommercialPolicies");
        }
    }
}
