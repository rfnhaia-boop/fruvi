using Fruvi.Api.Catalog;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Tests;

public class StockTests
{
    private static FruviDbContext Db()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        db.UserProfiles.Add(new UserProfile { Id = "u1", Name = "Ana", Email = "ana@teste.fruvi.dev" });
        db.SaveChanges();
        return db;
    }

    private static Product Fruit(string id, string saleMode = "kg", string unit = "kg") =>
        new() { Id = id, Name = id, Category = "frutas", SaleMode = saleMode, Unit = unit, Price = 10m, Active = true };

    private static OrderLineItem Line(string product, string label, int quantity = 1) =>
        new() { ProductId = product, ProductName = product, Label = label, Quantity = quantity, UnitPrice = 5m };

    private static Dictionary<string, Product> ById(params Product[] products) => products.ToDictionary(p => p.Id);

    [Theory]
    [InlineData("kg", "kg", "500 g", 500)]
    [InlineData("kg", "kg", "1 kg · Pronta hoje", 1000)]
    [InlineData("kg", "kg", "1,5 kg", 1500)]
    [InlineData("kg", "kg", "Caixa fechada", 0)]
    [InlineData("un", "un", "1 un · Madura", 1000)]
    [InlineData("un", "un", "2 un", 2000)]
    [InlineData("un", "bandeja 250g", "bandeja 250g", 1000)]
    [InlineData("un", "bandeja 250g", "2× bandeja 250g", 2000)]
    public void Cada_porcao_consome_o_que_ela_pesa(string saleMode, string unit, string label, int expected) =>
        Assert.Equal(expected, StockControl.PerPortion(Fruit("x", saleMode, unit), label));

    [Fact]
    public async Task Venda_baixa_e_no_zero_o_produto_sai_da_loja()
    {
        var db = Db();
        var banana = Fruit("banana"); StockControl.Set(banana, 2m);
        db.Products.Add(banana); db.SaveChanges();

        var lines = new[] { Line("banana", "500 g", 3) };
        Assert.Null(await StockControl.TakeAsync(db, ById(banana), lines, default));

        var now = db.Products.AsNoTracking().Single();
        Assert.Equal(500, now.StockMilli);
        Assert.Equal(1, now.Stock);
        Assert.Equal(1500, lines[0].StockMilli);
        Assert.False(StockControl.SoldOut(now));

        Assert.Null(await StockControl.TakeAsync(db, ById(banana), [Line("banana", "500 g")], default));
        now = db.Products.AsNoTracking().Single();
        Assert.Equal(0, now.Stock);
        Assert.True(StockControl.SoldOut(now));
    }

    [Fact]
    public async Task Faltou_de_um_produto_nao_baixa_nenhum()
    {
        var db = Db();
        var banana = Fruit("banana"); StockControl.Set(banana, 5m);
        var manga = Fruit("manga"); StockControl.Set(manga, 0.5m);
        db.Products.AddRange(banana, manga); db.SaveChanges();

        var missing = await StockControl.TakeAsync(db, ById(banana, manga), [Line("banana", "1 kg"), Line("manga", "1 kg")], default);

        Assert.Equal("manga", missing?.Id);
        Assert.Equal(5000, db.Products.AsNoTracking().Single(p => p.Id == "banana").StockMilli);
        Assert.Equal(500, db.Products.AsNoTracking().Single(p => p.Id == "manga").StockMilli);
    }

    [Fact]
    public async Task Quem_nao_tem_quantidade_informada_continua_vendendo_como_antes()
    {
        var db = Db();
        var uva = Fruit("uva");
        db.Products.Add(uva); db.SaveChanges();

        var line = Line("uva", "1 kg", 99);
        Assert.Null(await StockControl.TakeAsync(db, ById(uva), [line], default));
        Assert.Equal(0, line.StockMilli);
        Assert.Equal(24, db.Products.AsNoTracking().Single().Stock);
        Assert.False(StockControl.SoldOut(uva));
    }

    [Fact]
    public async Task Pedido_recusado_devolve_a_fruta_uma_vez_so()
    {
        var db = Db();
        var banana = Fruit("banana"); StockControl.Set(banana, 3m);
        db.Products.Add(banana); db.SaveChanges();
        var order = new Order { Id = "o1", UserId = "u1", CustomerName = "Ana", Total = 10m, LineItems = [Line("banana", "1 kg", 2)] };
        await StockControl.TakeAsync(db, ById(banana), order.LineItems.ToList(), default);
        db.Orders.Add(order); db.SaveChanges();

        await StockControl.ReturnAsync(db, order, default);
        db.SaveChanges();
        await StockControl.ReturnAsync(db, order, default);

        var now = db.Products.AsNoTracking().Single();
        Assert.Equal(3000, now.StockMilli);
        Assert.Equal(3, now.Stock);
    }
}
