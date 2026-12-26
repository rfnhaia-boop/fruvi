using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fruvi.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class PorcaoMinima : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MinPortionG",
                table: "Products",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // pedidos do time de design: alho a partir de 200g, categoria com nome de verdade e a cambuci junto das outras pimentas
            migrationBuilder.Sql("""UPDATE "Products" SET "MinPortionG" = 200 WHERE "Id" = 'alho-extra-tipo-7' AND "SaleMode" = 'kg' AND "Unit" = '1 kg';""");
            migrationBuilder.Sql("""UPDATE "Products" SET "Category" = 'temperos' WHERE "Id" = 'pimenta-cambuci' AND "Category" = 'legumes';""");
            migrationBuilder.Sql("""UPDATE "CatalogCategories" SET "Name" = 'Ovos e grãos' WHERE "Key" = 'outros' AND "Name" = 'Outros';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinPortionG",
                table: "Products");
        }
    }
}
