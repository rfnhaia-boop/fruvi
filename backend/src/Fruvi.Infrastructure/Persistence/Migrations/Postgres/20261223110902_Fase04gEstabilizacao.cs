using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class Fase04gEstabilizacao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "BoxContent",
                table: "SupplierItems",
                type: "numeric(12,4)",
                precision: 12,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Disabled",
                table: "SupplierItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "Factor",
                table: "SupplierItems",
                type: "numeric(12,4)",
                precision: 12,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FactorManual",
                table: "SupplierItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Grade",
                table: "SupplierItems",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAtUtc",
                table: "SupplierItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OriginalName",
                table: "SupplierItems",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Size",
                table: "SupplierItems",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Variety",
                table: "SupplierItems",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "SupplierItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Box",
                table: "PriceListLines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Confidence",
                table: "PriceListLines",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Doubt",
                table: "PriceListLines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "Factor",
                table: "PriceListLines",
                type: "numeric(12,4)",
                precision: 12,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CategoriesCsv",
                table: "Coupons",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "ExcludeBulk",
                table: "Coupons",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ExcludePromo",
                table: "Coupons",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ExcludedIdsCsv",
                table: "Coupons",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "MaxDiscount",
                table: "Coupons",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxPerCustomer",
                table: "Coupons",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxPerPeriod",
                table: "Coupons",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxUses",
                table: "Coupons",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Period",
                table: "Coupons",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProductIdsCsv",
                table: "Coupons",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ReturnRule",
                table: "Coupons",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "StartsAtUtc",
                table: "Coupons",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CouponUses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<string>(type: "text", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Counts = table.Column<bool>(type: "boolean", nullable: false),
                    Discount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    ReturnRule = table.Column<string>(type: "text", nullable: false),
                    ReservedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConsumedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CouponUses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryCalendars",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Weekdays = table.Column<string>(type: "text", nullable: false),
                    DaysAhead = table.Column<int>(type: "integer", nullable: false),
                    MinLeadDays = table.Column<int>(type: "integer", nullable: false),
                    OrderUntilMinutes = table.Column<int>(type: "integer", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryCalendars", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Date = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Slots = table.Column<string>(type: "text", nullable: false),
                    OrderUntil = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryExceptions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FinancialEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<string>(type: "text", nullable: false),
                    ProviderPaymentId = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Storefronts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    BestMode = table.Column<string>(type: "text", nullable: false),
                    BestRank = table.Column<string>(type: "text", nullable: false),
                    BestDays = table.Column<int>(type: "integer", nullable: false),
                    BestMinOrders = table.Column<int>(type: "integer", nullable: false),
                    BestLimit = table.Column<int>(type: "integer", nullable: false),
                    EditorialIdsCsv = table.Column<string>(type: "text", nullable: false),
                    PremiumIdsCsv = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Storefronts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CouponUses_Code_UserId",
                table: "CouponUses",
                columns: new[] { "Code", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_CouponUses_OrderId",
                table: "CouponUses",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryExceptions_Date",
                table: "DeliveryExceptions",
                column: "Date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEvents_Key",
                table: "FinancialEvents",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEvents_OrderId",
                table: "FinancialEvents",
                column: "OrderId");

            // pedidos que já tinham cupom entram na contagem, com a situação que têm hoje
            migrationBuilder.Sql("""
                INSERT INTO "CouponUses" ("OrderId", "Code", "UserId", "State", "Counts", "Discount", "ReturnRule", "ReservedAtUtc", "ConsumedAtUtc", "ClosedAtUtc")
                SELECT o."Id", o."AppliedCouponCode", o."UserId",
                  CASE WHEN o."PaymentStatus" = 'refunded' THEN 'cancelled' WHEN o."Stage" = -3 OR o."PaymentStatus" IN ('expired', 'cancelled') THEN 'released' WHEN o."PaymentStatus" = 'paid' OR o."Stage" >= -1 THEN 'consumed' ELSE 'reserved' END,
                  CASE WHEN o."Stage" = -3 OR o."PaymentStatus" IN ('expired', 'cancelled') OR (o."PaymentStatus" = 'refunded' AND o."ReleasedAtUtc" IS NOT NULL) THEN FALSE ELSE TRUE END,
                  o."CouponDiscount", '', o."CreatedAtUtc", CASE WHEN o."PaymentStatus" IN ('paid', 'refunded') OR o."Stage" >= -1 THEN COALESCE(o."PaidAtUtc", o."CreatedAtUtc") END, o."ReleasedAtUtc"
                FROM "Orders" o WHERE o."AppliedCouponCode" IS NOT NULL AND o."AppliedCouponCode" <> '';
                """);
            // nomes aprendidos antes desta versão começam na versão 1
            migrationBuilder.Sql("""UPDATE "SupplierItems" SET "Version" = 1, "OriginalName" = "Label", "LastSeenAtUtc" = "ConfirmedAtUtc" """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CouponUses");

            migrationBuilder.DropTable(
                name: "DeliveryCalendars");

            migrationBuilder.DropTable(
                name: "DeliveryExceptions");

            migrationBuilder.DropTable(
                name: "FinancialEvents");

            migrationBuilder.DropTable(
                name: "Storefronts");

            migrationBuilder.DropColumn(
                name: "BoxContent",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Disabled",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Factor",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "FactorManual",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Grade",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "LastSeenAtUtc",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "OriginalName",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Size",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Variety",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "SupplierItems");

            migrationBuilder.DropColumn(
                name: "Box",
                table: "PriceListLines");

            migrationBuilder.DropColumn(
                name: "Confidence",
                table: "PriceListLines");

            migrationBuilder.DropColumn(
                name: "Doubt",
                table: "PriceListLines");

            migrationBuilder.DropColumn(
                name: "Factor",
                table: "PriceListLines");

            migrationBuilder.DropColumn(
                name: "CategoriesCsv",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "ExcludeBulk",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "ExcludePromo",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "ExcludedIdsCsv",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "MaxDiscount",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "MaxPerCustomer",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "MaxPerPeriod",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "MaxUses",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "Period",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "ProductIdsCsv",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "ReturnRule",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "StartsAtUtc",
                table: "Coupons");
        }
    }
}
