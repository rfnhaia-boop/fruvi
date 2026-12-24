using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class Fase04Compras : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CommercialPolicies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    SurchargeOnListPct = table.Column<decimal>(type: "TEXT", precision: 7, scale: 2, nullable: false),
                    FloorMarkupPct = table.Column<decimal>(type: "TEXT", precision: 7, scale: 2, nullable: false),
                    PaymentFeePct = table.Column<decimal>(type: "TEXT", precision: 7, scale: 2, nullable: true),
                    OtherCostPerUnit = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialPolicies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlannedPurchases",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    Demand = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    Boxes = table.Column<int>(type: "INTEGER", nullable: false),
                    BoxContent = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    LooseQty = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    Estimated = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    PaidTotal = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    BoughtQty = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    CreatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DoneAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlannedPurchases", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriceListFiles",
                columns: table => new
                {
                    PriceListId = table.Column<int>(type: "INTEGER", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceListFiles", x => x.PriceListId);
                });

            migrationBuilder.CreateTable(
                name: "PriceListLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PriceListId = table.Column<int>(type: "INTEGER", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    RawText = table.Column<string>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Variety = table.Column<string>(type: "TEXT", nullable: false),
                    Grade = table.Column<string>(type: "TEXT", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", nullable: false),
                    Price = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    Content = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    ContentUnit = table.Column<string>(type: "TEXT", nullable: false),
                    BoxPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    BoxContent = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    DiscountPct = table.Column<decimal>(type: "TEXT", precision: 6, scale: 2, nullable: true),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    Match = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    AppliedCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    PreviousCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    PreviousBoxCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    PreviousSupplier = table.Column<string>(type: "TEXT", nullable: false),
                    AppliedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceListLines", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriceLists",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    TableDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ValidUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    Hash = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false),
                    ReadNote = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DecidedBy = table.Column<string>(type: "TEXT", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceLists", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProductCostHistory",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    ListPrice = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    DiscountPct = table.Column<decimal>(type: "TEXT", precision: 6, scale: 2, nullable: false),
                    Cost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: false),
                    PriceListId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    By = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductCostHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupplierItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<string>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", nullable: false),
                    Content = table.Column<decimal>(type: "TEXT", precision: 12, scale: 4, nullable: true),
                    ContentUnit = table.Column<string>(type: "TEXT", nullable: false),
                    DiscountPct = table.Column<decimal>(type: "TEXT", precision: 6, scale: 2, nullable: true),
                    ConfirmedBy = table.Column<string>(type: "TEXT", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Suppliers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    LegalName = table.Column<string>(type: "TEXT", nullable: false),
                    Cnpj = table.Column<string>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    ContactName = table.Column<string>(type: "TEXT", nullable: false),
                    Phone = table.Column<string>(type: "TEXT", nullable: false),
                    WhatsApp = table.Column<string>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", nullable: false),
                    Address = table.Column<string>(type: "TEXT", nullable: false),
                    BoxLocation = table.Column<string>(type: "TEXT", nullable: false),
                    ServiceDays = table.Column<string>(type: "TEXT", nullable: false),
                    OrderCutoff = table.Column<string>(type: "TEXT", nullable: false),
                    MinOrder = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    LeadTimeDays = table.Column<int>(type: "INTEGER", nullable: true),
                    PaymentTerms = table.Column<string>(type: "TEXT", nullable: false),
                    DefaultDiscountPct = table.Column<decimal>(type: "TEXT", precision: 6, scale: 2, nullable: false),
                    SeparationBy = table.Column<string>(type: "TEXT", nullable: false),
                    DeliveryBy = table.Column<string>(type: "TEXT", nullable: false),
                    DeliveryCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    SeparationCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    Notes = table.Column<string>(type: "TEXT", nullable: false),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Suppliers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupplierTerms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: false),
                    ValidFrom = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ValidTo = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DiscountPct = table.Column<decimal>(type: "TEXT", precision: 6, scale: 2, nullable: false),
                    MinOrder = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    DeliveryCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    SeparationCost = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: true),
                    PaymentTerms = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierTerms", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PriceListLines_PriceListId",
                table: "PriceListLines",
                column: "PriceListId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceListLines_ProductId",
                table: "PriceListLines",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceLists_SupplierId_Hash",
                table: "PriceLists",
                columns: new[] { "SupplierId", "Hash" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductCostHistory_ProductId_Date",
                table: "ProductCostHistory",
                columns: new[] { "ProductId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierItems_ProductId",
                table: "SupplierItems",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierItems_SupplierId_Key",
                table: "SupplierItems",
                columns: new[] { "SupplierId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_Name",
                table: "Suppliers",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierTerms_SupplierId",
                table: "SupplierTerms",
                column: "SupplierId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CommercialPolicies");

            migrationBuilder.DropTable(
                name: "PlannedPurchases");

            migrationBuilder.DropTable(
                name: "PriceListFiles");

            migrationBuilder.DropTable(
                name: "PriceListLines");

            migrationBuilder.DropTable(
                name: "PriceLists");

            migrationBuilder.DropTable(
                name: "ProductCostHistory");

            migrationBuilder.DropTable(
                name: "SupplierItems");

            migrationBuilder.DropTable(
                name: "Suppliers");

            migrationBuilder.DropTable(
                name: "SupplierTerms");
        }
    }
}
