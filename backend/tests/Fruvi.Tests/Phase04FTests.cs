using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Money;
using Fruvi.Api.Payments;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SkiaSharp;

namespace Fruvi.Tests;

/// <summary>Regressões do que a auditoria da Fase 04F encontrou. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04FTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04f-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04f_{Guid.NewGuid():N}";
    private static readonly DateOnly Dec22 = new(2026, 12, 22);

    private FruviDbContext New()
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options);
        var connection = new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString();
        return new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(connection).Options);
    }

    private async Task<FruviDbContext> Fresh()
    {
        var db = New();
        await TestDb.PrepareAsync(db);
        db.ActorId = "u1"; db.Actor = "equipe: teste";
        return db;
    }

    public void Dispose()
    {
        if (Postgres is null)
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
        }
        else
        {
            using var db = New();
            NpgsqlConnection.ClearAllPools();
            db.Database.EnsureDeleted();
        }
    }

    [Theory]
    [InlineData("Até 25/12", "2026-12-26T03:00")]
    [InlineData("31/01/2027", "2027-02-01T03:00")]
    [InlineData("até 5/1", "2027-01-06T03:00")]
    [InlineData("vence 20/12", "2026-12-21T03:00")]
    [InlineData("2020-01-01", "2020-01-02T03:00")]
    [InlineData("Até domingo", null)]
    [InlineData("Tempo limitado", null)]
    [InlineData("31/02", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_date_written_on_the_coupon_is_a_real_deadline(string? text, string? utc) =>
        Assert.Equal(utc is null ? null : DateTime.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), CouponRewards.DeadlineUtc(text, Dec22));

    [Fact]
    public async Task Expired_store_coupon_is_gone_for_customers_but_still_visible_in_the_panel()
    {
        await using var db = await Fresh();
        var now = DateTime.UtcNow;
        db.Coupons.AddRange(new Coupon { Code = "VENCIDO", Type = "pct", Value = 0.1m, ExpiresAtUtc = now.AddMinutes(-1) },
            new Coupon { Code = "VALENDO", Type = "pct", Value = 0.1m, ExpiresAtUtc = now.AddDays(1) }, new Coupon { Code = "ABERTO", Type = "pct", Value = 0.1m });
        await db.SaveChangesAsync();
        foreach (var user in new[] { "", "u1" })
        {
            Assert.Equal(["ABERTO", "VALENDO"], (await CouponRewards.AvailableAsync(db, user, now, default)).Select(c => c.Code).Order());
            Assert.Equal(3, (await CouponRewards.AvailableAsync(db, user, now, default, includeExpired: true)).Count);
        }
    }

    private static Order Paid(string id, decimal total) => new()
    {
        Id = id, UserId = "u1", CustomerName = "Cliente", Total = total, Subtotal = total, PaymentMethod = "pix", PaymentStatus = "paid",
        PaidAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow, Stage = OrderStage.Entregue
    };

    private static FinancialIssue Issue(string order, string kind, decimal amount, string status = "open") => new()
    {
        OrderId = order, Kind = kind, Amount = amount, Status = status, ResolvedAtUtc = status == "resolved" ? DateTime.UtcNow : null, ProviderPaymentId = kind
    };

    private static async Task<(decimal Received, decimal Returned, decimal Balance, decimal ToReturn)> Cash(FruviDbContext db)
    {
        var today = FinanceRanges.Day(DateTime.UtcNow);
        var json = JsonSerializer.SerializeToElement(await FinanceQueries.CashAsync(db, new(today, today, "Hoje"), default));
        decimal Of(string key) => json.GetProperty(key).GetDecimal();
        return (Of("received"), Of("returned"), Of("balance"), Of("toReturn"));
    }

    [Fact]
    public async Task Cash_paid_at_the_door_shows_up_until_someone_confirms_it()
    {
        await using var db = await Fresh();
        Order Door(string id, decimal total, OrderStage stage) => new()
        {
            Id = id, UserId = "u1", CustomerName = "Cliente", Total = total, Subtotal = total, PaymentMethod = "none", PaymentStatus = "none", CreatedAtUtc = DateTime.UtcNow, Stage = stage
        };
        db.Orders.AddRange(Door("FRV-A", 50m, OrderStage.Entregue), Door("FRV-B", 30m, OrderStage.Entregue), Door("FRV-C", 20m, OrderStage.Recusado), Paid("FRV-D", 40m));
        db.PaymentLogs.Add(new PaymentLog { OrderId = "FRV-B", Event = "cash_received", Amount = 30m, AtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var today = FinanceRanges.Day(DateTime.UtcNow);
        var wait = JsonSerializer.SerializeToElement(await FinanceQueries.CashAsync(db, new(today, today, "Hoje"), default)).GetProperty("cashToConfirm");
        Assert.Equal((1, 50m), (wait.GetProperty("orders").GetInt32(), wait.GetProperty("amount").GetDecimal()));
    }

    [Fact]
    public async Task Text_written_by_the_team_reaches_the_store_as_text_only()
    {
        await using var db = await Fresh();
        const string tag = "<img src=x onerror=\"a()\">";
        db.Products.Add(new Product { Id = "px", Name = "Uva " + tag, Description = tag, Unit = "1 kg", Price = 10m });
        db.Campaigns.Add(new Campaign { Id = "cx", Title = tag, Cta = tag, ActionScript = "ddOpenList('all', null, 'Tudo')" });
        db.Coupons.Add(new Coupon { Code = "X1", Description = tag, Conditions = "Até 25/12" });
        var config = await db.AppConfigSettings.FirstOrDefaultAsync();
        if (config is null) db.AppConfigSettings.Add(config = new AppConfigSetting());
        config.QuizJson = JsonSerializer.Serialize(new { title = "Café \\ " + tag, items = new[] { "a", "b" } });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var product = await db.Products.SingleAsync(p => p.Id == "px");
        var campaign = await db.Campaigns.SingleAsync(c => c.Id == "cx");
        var coupon = await db.Coupons.SingleAsync(c => c.Code == "X1");
        foreach (var text in new[] { product.Name, product.Description, campaign.Title, campaign.Cta, coupon.Description })
            Assert.True(text.IndexOfAny(['<', '>', '"']) < 0, text);
        Assert.Equal("Até 25/12", coupon.Conditions);
        Assert.Equal("ddOpenList('all', null, 'Tudo')", campaign.ActionScript);
        // a configuração continua sendo JSON válido, com o mesmo formato
        using var saved = JsonDocument.Parse((await db.AppConfigSettings.FirstAsync()).QuizJson);
        Assert.Equal(2, saved.RootElement.GetProperty("items").GetArrayLength());
        Assert.True(saved.RootElement.GetProperty("title").GetString()!.IndexOfAny(['<', '>', '"']) < 0);

        product.Name = "Uva <b>doce</b>";
        await db.SaveChangesAsync();
        Assert.DoesNotContain('<', (await db.Products.AsNoTracking().SingleAsync(p => p.Id == "px")).Name);
    }

    [Fact]
    public void Every_part_of_the_order_result_closes_in_cents_and_the_column_adds_up()
    {
        var r = new ProfitabilityEngine().Evaluate(new OrderEconomics
        {
            Lines = [new EconomicLine(1, "a", "", 33.33m, 0m, 1.2345m, true, 7m), new EconomicLine(2, "b", "", 11.11m, 0m, 0.3333m, true, 1m)],
            Total = 44.44m, FeePct = 4.98m, Installments = 1, TaxPct = 4.05m, PackagingEstimate = 0.85m, LogisticsEstimate = 3.2m, OtherCostPerUnit = 0.0333m
        });
        Assert.All(new[] { r.Taxes, r.Cogs, r.PaymentFee, r.OtherVariable, r.Contribution }, a => Assert.Equal(Math.Round(a.Value!.Value, 2), a.Value!.Value));
        Assert.Equal(44.44m - r.Taxes.Value!.Value - r.Cogs.Value!.Value - r.PaymentFee.Value!.Value - 0.85m - 3.2m - r.OtherVariable.Value!.Value, r.Contribution.Value);
    }

    [Fact]
    public async Task Cash_counts_money_given_back_once_whatever_record_brought_it()
    {
        await using var db = await Fresh();
        var cancelled = Paid("FRV-B", 30m); cancelled.Stage = OrderStage.Recusado;
        var lateKept = Paid("FRV-D", 20m);
        db.Orders.AddRange(Paid("FRV-A", 50m), cancelled, Paid("FRV-C", 40m), lateKept, Paid("FRV-E", 10m));
        db.FinancialIssues.AddRange(
            Issue("FRV-A", "refund_done", 50m),                                                    // estorno pelo provedor
            Issue("FRV-B", "cancelled_paid", 30m, "resolved"), Issue("FRV-B", "refund_done", 30m), // o mesmo dinheiro em dois registros
            Issue("FRV-C", "refund_partial", 5m),
            Issue("FRV-D", "late_payment", 20m, "resolved"),                                       // pedido reaberto: ficou com a loja
            Issue("FRV-E", "duplicate_payment", 10m));                                             // entrou duas vezes, falta devolver uma
        db.FinancialAdjustments.AddRange(
            new FinancialAdjustment { OrderId = "FRV-C", Kind = "return", Amount = 3m, Status = "settled", ClosedAtUtc = DateTime.UtcNow, Note = "x" },
            new FinancialAdjustment { OrderId = "FRV-C", Kind = "return", Amount = 2m, Status = "pending", Note = "x" });
        await db.SaveChangesAsync();
        Assert.Equal((160m, 88m, 72m, 12m), await Cash(db));

        await db.FinancialIssues.Where(i => i.Kind == "duplicate_payment").ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "resolved").SetProperty(i => i.ResolvedAtUtc, DateTime.UtcNow));
        Assert.Equal((160m, 98m, 62m, 2m), await Cash(db));
    }

    [Fact]
    public async Task New_table_warns_when_a_store_coupon_would_sell_below_cost()
    {
        await using var db = await Fresh();
        db.Products.Add(new Product { Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = 4m, Price = 6m, ImgKey = "banana", Stock = 100 });
        db.Suppliers.Add(new Supplier { Name = "Fornecedor Teste", BoxLocation = "Box 000" });
        db.Coupons.Add(new Coupon { Code = "DEZ", Type = "pct", Value = 0.10m });
        await db.SaveChangesAsync();
        var list = await Import(db, "Banana nanica 5,80");
        var impact = JsonSerializer.SerializeToElement(await Impact.ForAsync(db, list, await PriceListService.EvaluateAsync(db, list, default), default));
        Assert.Equal(10m, impact.GetProperty("couponPct").GetDecimal());
        Assert.Equal(1, impact.GetProperty("coupons").GetArrayLength());
    }

    private static async Task<PriceList> Import(FruviDbContext db, string text)
    {
        var supplier = await db.Suppliers.FirstAsync();
        return await PriceListService.CreateAsync(db, new(supplier.Id, PriceListService.Today, null, "partial", null), "text", "",
            Encoding.UTF8.GetBytes(text), "text/plain", TableText.FromText(text), "Texto colado.", default);
    }

    // ---------- leitura da tabela como o fornecedor manda ----------

    private const string RealShape = "TABELA DE PREÇOS DO DIA;;;\nPRODUTO;QUANTIDADE;VALOR KG;VALOR CAIXA\nBANANA NANICA;KG;R$ 4,50;R$ 85,00\nCOCO VERDE;10 UND;R$ 45,00;\nKIWI BANDEJA;500 GR;R$ 15,00;\nLARANJA PERA;5 KG;R$ 14,00;\nOVOS;30 OVOS;R$ 18,00;\nALHO DESCASCADO;1 KG;R$ 22,00;";

    [Fact]
    public void Table_with_a_title_and_the_unit_under_quantity_is_read()
    {
        var lines = TableText.FromText(RealShape);
        Assert.Equal([("BANANA NANICA", "kg", 4.5m, null, 85m), ("COCO VERDE", "conjunto", 45m, 10m, null), ("KIWI BANDEJA", "conjunto", 15m, 500m, null),
            ("LARANJA PERA", "conjunto", 14m, 5m, null), ("OVOS", "conjunto", 18m, 30m, null), ("ALHO DESCASCADO", "kg", 22m, null, (decimal?)null)],
            lines.Select(l => (l.Name, l.Unit, l.Price!.Value, l.Content, l.BoxPrice)));
    }

    [Theory]
    [InlineData("COCO VERDE", "10 un", "un", 45.0)]      // o mesmo conjunto
    [InlineData("COCO VERDE", "1 un", "un", 4.5)]
    [InlineData("KIWI BANDEJA", "Bandeja 500g", "un", 15.0)]
    [InlineData("KIWI BANDEJA", "1 kg", "kg", 30.0)]
    [InlineData("LARANJA PERA", "1 kg", "kg", 2.8)]
    [InlineData("ALHO DESCASCADO", "1 kg", "kg", 22.0)]
    [InlineData("LARANJA PERA", "1 un", "un", null)]     // de peso para unidade ninguém sabe: não inventa
    public void Price_of_a_bundle_is_not_the_price_of_one(string name, string unit, string mode, double? cost)
    {
        var line = TableText.FromText(RealShape).Single(l => l.Name == name);
        var converted = TableText.Convert(line.Price!.Value, line.Unit, line.Content, line.ContentUnit, TableText.ProductPackaging(unit, mode));
        Assert.Equal((decimal?)cost, converted.Price);
    }

    [Fact]
    public void Loose_text_uses_the_header_to_know_the_box_price()
    {
        var with = TableText.FromText("PRODUTO QUANTIDADE VALOR KG VALOR CAIXA\nMANGA PALMER KG R$ 4,50 R$ 77,00\nLARANJA 5 KG R$ 14,00\nMELANCIA G 9 - 10 KG UND R$ 25,00");
        Assert.Equal([("MANGA PALMER", "kg", 4.5m, 77m), ("LARANJA", "conjunto", 14m, null), ("MELANCIA G 9 - 10 KG", "un", 25m, (decimal?)null)], with.Select(l => (l.Name, l.Unit, l.Price!.Value, l.BoxPrice)));
        Assert.Null(TableText.FromText("Bom dia\nMANGA PALMER KG R$ 4,50 R$ 77,00")[0].BoxPrice); // sem cabeçalho não dá para saber
    }

    [Fact]
    public void Photo_is_enlarged_and_loses_the_grid_but_keeps_the_letters()
    {
        using var photo = new SKBitmap(400, 200);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(SKColors.White);
            using var ink = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(0, 50, 400, 1, ink); canvas.DrawRect(200, 0, 1, 200, ink); // grade
            canvas.DrawRect(20, 20, 6, 8, ink);                                          // "letra"
        }
        using var encoded = photo.Encode(SKEncodedImageFormat.Png, 100);
        // 04G: o preparo passou para PhotoTable, que apaga a grade ao montar as tiras de cada coluna
        var sheet = PhotoTable.Prepare(encoded.ToArray())!;
        byte At(int x, int y) => PhotoTable.WithoutGrid(sheet)[y * sheet.W + x];
        Assert.Equal(2000, sheet.W);
        Assert.True(At(1500, 252) > 240 && At(1002, 800) > 240);
        Assert.True(At(115, 120) < 40);
        Assert.Null(PhotoTable.Prepare([1, 2, 3]));
    }
}
