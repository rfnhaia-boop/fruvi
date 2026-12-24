using Fruvi.Algorithms.Intelligence;
using Fruvi.Algorithms.Pricing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Fase 04I: contas da inteligência comercial. Os resultados esperados foram feitos à mão, fora do código.</summary>
public sealed class Phase04ITests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly PricingCosts None = new(0m, 0m, 0m, 0m, 0m, "teste");
    private static readonly PricingCosts Full = new(4m, 6m, 1.5m, 2.5m, 0.05m, "teste");

    private static Product P(string name, string unit = "1 kg", decimal price = 6.49m, decimal cost = 4m) => new() { Id = "x", Name = name, Unit = unit, SaleMode = unit.Contains("kg") ? "kg" : "un", Price = price, Cost = cost };
    private static int _id;
    private static MarketReference M(string name, decimal price = 6.99m, string store = "", string pack = "loose", string conf = "high", string variety = "", decimal? promo = null, int age = 1, string unit = "kg", string cls = "conventional", bool wholesale = false) => new()
    { Id = ++_id, ProductId = "x", Establishment = store.Length > 0 ? store : "Loja " + _id, ProductName = name, Variety = variety, Packaging = pack, Unit = unit, NormalPrice = price, PromoPrice = promo, Confidence = conf, CollectedOn = Today.AddDays(-age), Classification = cls, Wholesale = wholesale };

    // ---------- equivalência ----------
    [Theory]
    [InlineData("Manga Palmer", "1 kg", "Manga Palmer kg", "A")]
    [InlineData("Manga Palmer", "1 kg", "Manga Keitt kg", "D")]
    [InlineData("Manga Palmer", "1 kg", "Manga kg", "B")]
    [InlineData("Alho Extra Tipo 7", "1 kg", "Alho Tipo 6", "D")]
    [InlineData("Alho Extra Tipo 7", "1 kg", "Alho descascado", "D")]
    [InlineData("Alho Extra Tipo 7", "1 kg", "Alho tipo 7", "A")]
    [InlineData("Melancia 9 a 11 kg", "1 un", "Melancia inteira 7 kg", "D")]
    [InlineData("Melancia 9 a 11 kg", "1 un", "Melancia inteira 10 kg", "A")]
    [InlineData("Tomate Salada Graúdo", "1 kg", "Tomate Carmem", "A")]
    [InlineData("Tomate Salada Graúdo", "1 kg", "Tomate Italiano", "D")]
    [InlineData("Limão", "1 kg", "Limão Tahiti", "A")]
    [InlineData("Limão", "1 kg", "Limão Siciliano", "D")]
    [InlineData("Banana Nanica", "1 kg", "Banana Prata", "D")]
    [InlineData("Batata Comum", "1 kg", "Batata Doce", "D")]
    [InlineData("Cenoura", "1 kg", "Mini Cenoura", "D")]
    [InlineData("Maçã Gala", "1 kg", "Maçã Gala Premium", "C")]
    public void Equivalence_grades(string mine, string unit, string other, string grade) =>
        Assert.Equal(grade, Equivalence.Of(P(mine, unit), M(other)).Grade);

    [Fact]
    public void Equivalence_packaging_and_promo_are_caveats_not_matches()
    {
        Assert.Equal("C", Equivalence.Of(P("Kiwi Verde"), M("Kiwi bandeja", pack: "tray")).Grade);
        Assert.Equal("C", Equivalence.Of(P("Cenoura"), M("Cenoura", price: 0m, promo: 3.99m)).Grade);
        Assert.Equal("B", Equivalence.Of(P("Cenoura"), M("Cenoura 1 kg", pack: "pack")).Grade);
        Assert.Equal("B", Equivalence.Of(P("Cenoura"), M("Cenoura", conf: "low")).Grade);
        Assert.Equal("D", Equivalence.Of(P("Manga Palmer"), M("Manga", variety: "Keitt")).Grade);
    }

    // casos encontrados na pesquisa real de 23/12
    [Fact]
    public void Egg_tray_is_compared_by_the_tray_and_big_bunches_are_not_compared_with_small_ones()
    {
        var eggs = P("Ovos", "Bandeja 30 ovos", 30.60m);
        Assert.Equal(26.90m, MarketPriceComparison.PerProductUnit(eggs, "un", 30m, 26.90m).Price);
        Assert.Equal(26.90m, MarketPriceComparison.PerProductUnit(eggs, "un", 20m, 17.9333m).Price);
        var bunch = P("Coentro", "Maço", 58.73m);
        var r = MarketPriceComparison.Compare(bunch, [M("Coentro", 5.99m, unit: "un"), M("Coentro", 4.98m, unit: "un")], Today, 15);
        Assert.Equal(0, r.Count);
        Assert.All(r.Items, i => Assert.Equal(("C", MarketPriceComparison.TooFar), (i.Grade, i.Why)));
        Assert.Equal("B", Equivalence.Of(P("Banana Nanica"), M("Banana Nanica 1 Unidade 228g")).Grade);
        Assert.Equal("A", Equivalence.Of(P("Repolho Verde", "1 un"), M("Repolho Verde 1 Unidade 1,691kg", unit: "un")).Grade);
    }

    // ---------- mercado ----------
    private static MarketReading Read(Product p, params MarketReference[] refs) =>
        MarketPosition.Read(MarketPriceComparison.Compare(p, refs, Today, 15), MarketPosition.DefaultBands, Today, 2);

    [Fact]
    public void Market_position_matches_the_hand_calculation()
    {
        var r = Read(P("Banana Nanica", price: 6.49m), M("Banana Nanica", 5.98m), M("Banana Nanica", 6.99m), M("Banana Nanica", 8.59m));
        // mediana 6,99: (6,49 ÷ 6,99 − 1) × 100 = −7,153...
        Assert.Equal(-7.15m, Math.Round(r.DifferencePct!.Value, 2));
        Assert.Equal("competitive", r.Key);
    }

    [Theory] // mediana 10,00; faixas −12, −3, 5, 15
    [InlineData(8.79, "very_below")]
    [InlineData(8.80, "competitive")]
    [InlineData(9.69, "competitive")]
    [InlineData(9.70, "aligned")]
    [InlineData(10.50, "aligned")]
    [InlineData(10.51, "above")]
    [InlineData(11.50, "above")]
    [InlineData(11.51, "very_above")]
    public void Market_bands_include_their_edges(decimal price, string key) =>
        Assert.Equal(key, Read(P("Cenoura", price: price), M("Cenoura", 10m), M("Cenoura", 10m)).Key);

    [Fact]
    public void Market_does_not_conclude_from_one_store_expired_wholesale_or_organic()
    {
        Assert.Equal("insufficient", Read(P("Cenoura"), M("Cenoura", 20m)).Key);
        Assert.Equal("insufficient", Read(P("Cenoura")).Key);
        Assert.Equal("expired", Read(P("Cenoura"), M("Cenoura", 10m, age: 20), M("Cenoura", 10m, age: 30)).Key);
        Assert.Equal("insufficient", Read(P("Cenoura"), M("Cenoura", 10m), M("Cenoura", 5m, wholesale: true), M("Cenoura orgânica", 20m, cls: "organic")).Key);
        // a mesma loja duas vezes continua sendo uma loja só
        Assert.Equal("insufficient", Read(P("Cenoura"), M("Cenoura", 10m, "Igual"), M("Cenoura", 12m, "Igual")).Key);
    }

    [Theory]
    [InlineData("-12,-3,5,15", true)]
    [InlineData("5,-3,1,2", false)]
    [InlineData("-12,-3,5", false)]
    [InlineData("a,b,c,d", false)]
    public void Market_bands_are_validated(string csv, bool valid) => Assert.Equal(valid, MarketPosition.Parse(csv) is not null);

    // ---------- compra ----------
    [Fact]
    public void Max_cost_is_the_inverse_of_the_minimum_price()
    {
        // sem taxas, venda 11,50 e piso de 15% sobre o custo: 11,50 ÷ 1,15 = 10,00
        Assert.Equal(10.00m, BuyingAnalysis.MaxCost(11.50m, None, null, 15m).Cost);
        // margem de 20% sem taxas: 10,00 − 2,00 = 8,00, menor que o piso (8,69)
        Assert.Equal(8.00m, BuyingAnalysis.MaxCost(10m, None, 20m, 15m).Cost);
        for (var price = 2.03m; price < 40m; price += 1.37m)
        {
            var max = BuyingAnalysis.MaxCost(price, Full, 15m, 15m).Cost!.Value;
            Assert.True(PricingGuard.Minimum(max, Full, 15m, 15m).Price <= price, $"{price}: custo {max} não cabe");
            Assert.True(PricingGuard.Minimum(max + 0.05m, Full, 15m, 15m).Price > price, $"{price}: dava para pagar mais que {max}");
        }
    }

    private static BuyingInput Buy(decimal? cost, decimal price, params (int DaysAgo, decimal Cost)[] history) => new()
    {
        Today = Today, Price = price, Cost = cost, Costs = Full, TargetMarginPct = 15m, FloorMarkupPct = 15m,
        History = history.OrderByDescending(h => h.DaysAgo).Select(h => new CostPoint(Today.AddDays(-h.DaysAgo), h.Cost, 1)).ToList()
    };

    [Fact]
    public void Buying_measures_the_supplier_against_itself()
    {
        var r = BuyingAnalysis.Analyze(Buy(6m, 9m, (40, 5m), (10, 5.5m), (0, 6m)));
        Assert.Equal(20m, r.ChangePct[30]);            // 5,00 → 6,00
        Assert.Equal(9.09m, r.ChangePct[7]);           // 5,50 → 6,00
        Assert.Null(r.ChangePct[90]);                  // não havia custo há 90 dias: não inventa
        Assert.Equal((5.5m, 5m), (r.Previous!.Value, r.Lowest!.Value));
        // 30 dias a 5,00 + 10 dias a 5,50 + 1 dia a 6,00 = 211 ÷ 41
        Assert.Equal(211m / 41m, r.Average!.Value, 4);
    }

    [Fact]
    public void Buying_without_cost_is_unknown_and_above_the_ceiling_is_a_negotiation()
    {
        Assert.Equal("unknown", BuyingAnalysis.Analyze(Buy(null, 9m)).Key);
        var r = BuyingAnalysis.Analyze(Buy(9m, 10m, (0, 9m)));
        Assert.Equal("negotiate", r.Key);
        Assert.Equal(9m - r.MaxCost, r.Negotiate);
    }

    // ---------- curva ABC ----------
    private static PortfolioItem I(string id, decimal revenue, decimal? contribution = null, int orders = 1, string measure = "kg", decimal qty = 1m, int age = 90) => new(id, id, revenue, contribution, orders, measure, qty, null, age);

    [Fact]
    public void Abc_uses_the_accumulated_share_before_the_item()
    {
        // 50, 25, 15, 6, 4 → antes de cada um: 0, 50, 75, 90, 96
        var r = AbcCurve.Classify([I("a", 50m), I("b", 25m), I("c", 15m), I("d", 6m), I("e", 4m)], "revenue", 80m, 95m).Single();
        Assert.Equal("a:A b:A c:A d:B e:C", string.Join(" ", r.Rows.Select(x => $"{x.ProductId}:{x.Class}")));
        Assert.Equal(100m, r.Rows[^1].CumulativePct);
    }

    [Fact]
    public void Abc_keeps_negative_unknown_new_and_unsold_out_of_the_curve()
    {
        var rows = AbcCurve.Classify([I("bom", 10m, 8m), I("ruim", 10m, -3m), I("sem", 10m), I("novo", 0m, 0m, 0, age: 5), I("parado", 0m, 0m, 0)], "contribution", 80m, 95m).Single().Rows;
        string Of(string id) => rows.Single(x => x.ProductId == id).Class;
        Assert.Equal(("A", "negative", "unknown", "new", "no_sales"), (Of("bom"), Of("ruim"), Of("sem"), Of("novo"), Of("parado")));
    }

    [Fact]
    public void Abc_quantity_never_adds_kilos_to_units()
    {
        var r = AbcCurve.Classify([I("banana", 1m, qty: 100m), I("coco", 1m, measure: "un", qty: 3m)], "quantity", 80m, 95m);
        Assert.Equal(2, r.Count);
        Assert.Equal(3m, r.Single(x => x.Group == "un").Total);
    }

    [Fact]
    public void Abc_empty_or_negative_total_has_no_leader()
    {
        Assert.All(AbcCurve.Classify([], "revenue", 80m, 95m), r => Assert.Empty(r.Rows));
        Assert.DoesNotContain(AbcCurve.Classify([I("a", 1m, -5m), I("b", 1m, -1m)], "contribution", 80m, 95m).Single().Rows, x => x.Class is "A" or "B" or "C");
        Assert.Null(AbcCurve.Parse("95,80"));
        Assert.Null(AbcCurve.Parse("0,100,3"));
    }

    // ---------- sacola ----------
    private static Basket B(params string[] ids) => new(ids.ToDictionary(i => i, _ => (decimal?)2m), 10m * ids.Length);

    [Fact]
    public void Basket_lift_and_chi_square_by_hand()
    {
        // 200 pedidos: 40 com os dois, 20 só batata, 40 só cebola, 100 nenhum
        var baskets = Enumerable.Repeat(B("batata", "cebola"), 40).Concat(Enumerable.Repeat(B("batata"), 20)).Concat(Enumerable.Repeat(B("cebola"), 40)).Concat(Enumerable.Repeat(B("kiwi"), 100)).ToList();
        var p = BasketAnalysis.Analyze(baskets, 100, 5).Pairs.Single();
        // suporte 40/200; confiança 40/60; lift 40×200 ÷ (60×80); χ² = 200 × (40×100 − 20×40)² ÷ (60×140×80×120)
        Assert.Equal((20m, 66.67m, 1.67m, 25.40m), (p.SupportPct, p.ConfidencePct, p.Lift, p.ChiSquare));
        Assert.Equal(("batata", "cebola", "strong"), (p.A, p.B, p.Evidence));
    }

    [Fact]
    public void Basket_ignores_popular_items_that_meet_by_chance()
    {
        // independentes: 80% levam banana, 50% levam maçã, 40% levam as duas
        var baskets = Enumerable.Repeat(B("banana", "maca"), 400).Concat(Enumerable.Repeat(B("banana"), 400)).Concat(Enumerable.Repeat(B("maca"), 100)).Concat(Enumerable.Repeat(B("kiwi"), 100)).ToList();
        Assert.Empty(BasketAnalysis.Analyze(baskets, 100, 5).Pairs);
        // só 4% acima do acaso em 20 mil pedidos: passa no teste de coincidência, mas não ajuda a decidir
        var many = Enumerable.Repeat(B("banana", "maca"), 8320).Concat(Enumerable.Repeat(B("banana"), 7680)).Concat(Enumerable.Repeat(B("maca"), 1680)).Concat(Enumerable.Repeat(B("kiwi"), 2320)).ToList();
        Assert.Empty(BasketAnalysis.Analyze(many, 100, 5).Pairs);
    }

    [Fact]
    public void Basket_says_when_there_are_not_enough_orders()
    {
        var r = BasketAnalysis.Analyze(Enumerable.Repeat(B("a", "b"), 99).ToList(), 100, 5);
        Assert.False(r.Enough);
        Assert.Empty(r.Pairs);
        Assert.Contains("99", r.Reason);
    }

    // ---------- reação ao preço ----------
    [Fact]
    public void Equilibrium_and_max_discount_by_hand()
    {
        // sobrava 4,00 e passa a sobrar 2,50: 100 × 4 ÷ 2,5 = 160, 60% a mais
        var e = PriceResponse.Equilibrium(100m, 4m, 2.5m);
        Assert.Equal((160m, 60m), (e.RequiredQuantity!.Value, e.ChangePct!.Value));
        Assert.Null(PriceResponse.Equilibrium(100m, 4m, 0m).RequiredQuantity);  // sem sobra, nenhuma quantidade compensa
        Assert.Null(PriceResponse.Equilibrium(100m, null, 2m).RequiredQuantity);
        Assert.Equal(20m, PriceResponse.MaxDiscountPct(10m, 8m));
    }

    [Fact]
    public void Elasticity_recovers_a_known_curve_and_refuses_thin_history()
    {
        // quantidade = 100 × preço^−2
        PricePoint[] points = [.. new[] { 4m, 4.4m, 5m, 5.5m, 6m, 6.6m }.Select(p => new PricePoint(p, 100m / (p * p), 7, false))];
        var r = PriceResponse.Observe(points);
        Assert.Equal("observed", r.Status);
        Assert.Equal(-2m, r.Elasticity!.Value, 2);
        Assert.Equal("insufficient", PriceResponse.Observe(points[..3]).Status);
        Assert.Equal("insufficient", PriceResponse.Observe([.. points.Select(p => p with { Price = 5m })]).Status);
        Assert.Null(PriceResponse.Observe([.. points.Select(p => p with { Special = true })]).Elasticity); // período de promoção não conta
    }

    // ---------- simulador ----------
    private static readonly StrategyProduct[] Shop =
    [
        new("a", "A", 13.50m, 9m, 10m, 10m, 35m, 15m, 14m, 100m),
        new("b", "B", 5.00m, 4.8m, 5.33m, 10m, 35m, 15m, null, 50m),   // já abaixo do mínimo
        new("c", "C", 8.00m, null, null, 10m, 35m, 15m, 7m, 20m)      // sem custo
    ];
    private static StrategyResult Sim(StrategyScenario s, PricingCosts? c = null) => StrategySimulator.Run(Shop, s, c ?? None, 15m, "exact", MarketPosition.DefaultBands);

    [Fact]
    public void Simulator_today_against_today_is_zero_even_with_protection()
    {
        var r = Sim(new StrategyScenario());
        Assert.Equal((0m, 3, 0, 0), (r.Impact!.Value, r.Same, r.Up, r.Down));
        Assert.True(r.Rows.Single(x => x.Id == "b").BelowMinimum); // não muda, mas continua avisado
        Assert.Equal(66.67m, r.CoveragePct); // c vende e não tem custo
    }

    [Fact]
    public void Simulator_surcharge_impact_by_hand()
    {
        // sem taxas: A tabela 10 + 50% = 15,00 (era 13,50) × 100 = +150; B 5,33 + 50% = 7,995 → 8,00 (era 5,00) × 50 = +150
        var r = Sim(new StrategyScenario { Mode = "surcharge", SurchargePct = 50m });
        Assert.Equal((15.00m, 8.00m, 300m), (r.Rows[0].After, r.Rows[1].After, r.Impact!.Value));
        Assert.Equal(8.00m, r.Rows[2].After); // sem tabela, fica o de hoje
        // margem ponderada: (6,00×100 + 3,20×50) ÷ (15×100 + 8×50) = 760 ÷ 1900
        Assert.Equal(40m, r.After.AverageMarginPct);
    }

    [Fact]
    public void Simulator_protects_the_minimum_and_keeps_todays_price_without_market()
    {
        var market = Sim(new StrategyScenario { Mode = "market", MarketOffsetPct = -50m, Rounding = "x.99" });
        Assert.True(market.Rows[0].After >= market.Rows[0].Minimum);
        Assert.Equal(5.00m, market.Rows[1].After); // sem mercado: exatamente o de hoje, nem arredonda
        var promo = Sim(new StrategyScenario { DiscountPct = 60m });
        Assert.Equal(promo.Rows[0].Minimum, promo.Rows[0].After);
        Assert.Equal(5.00m, promo.Rows[1].After);
        Assert.True(Sim(new StrategyScenario { DiscountPct = 60m, Protect = false }).Rows[0].After < promo.Rows[0].Minimum);
    }

    [Fact]
    public void Simulator_supplier_discount_changes_cost_not_price()
    {
        var r = Sim(new StrategyScenario { SupplierDiscountPct = 20m });
        Assert.Equal((13.50m, 8m), (r.Rows[0].After, r.Rows[0].CostAfter!.Value)); // 10 − 20%
        Assert.Equal(100m, r.Rows[0].TotalAfter - r.Rows[0].TotalBefore);
        Assert.Null(Sim(new StrategyScenario(), None with { FeePct = null }).Impact); // taxa desconhecida não vira zero
    }

    // ---------- banco ----------
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04i-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04i_{Guid.NewGuid():N}";
    private bool _used;
    private DbContextOptions<T> Options<T>() where T : DbContext => Postgres is null
        ? new DbContextOptionsBuilder<T>().UseSqlite($"Data Source={_file};Default Timeout=30").Options
        : new DbContextOptionsBuilder<T>().UseNpgsql(new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString()).Options;
    private FruviDbContext New() => Postgres is null ? new SqliteFruviDbContext(Options<SqliteFruviDbContext>()) : new PostgresFruviDbContext(Options<PostgresFruviDbContext>());

    [Fact]
    public async Task Decisions_and_settings_survive_and_are_audited()
    {
        _used = true;
        await using (var db = New())
        {
            await TestDb.PrepareAsync(db);
            (db.ActorId, db.Actor) = ("u1", "equipe: teste");
            var policy = await db.CommercialPolicies.FirstOrDefaultAsync() ?? db.Add(new CommercialPolicy()).Entity;
            await db.SaveChangesAsync();
            (policy.MarketBands, policy.MarketMinStores, policy.AbcCuts, policy.AnalyticsMinOrders) = ("-10,-2,4,12", 3, "70,90", 50);
            db.RadarDecisions.Add(new RadarDecision { Key = "negotiate:banana", Fingerprint = "f", Action = "ignored", Reason = "fornecedor único", By = "equipe: teste", UntilUtc = DateTime.UtcNow.AddDays(7), DetailJson = "{}" });
            await db.SaveChangesAsync();
        }
        await using (var db = New())
        {
            var policy = await db.CommercialPolicies.AsNoTracking().FirstAsync();
            Assert.Equal(("-10,-2,4,12", 3, "70,90", 50), (policy.MarketBands, policy.MarketMinStores!.Value, policy.AbcCuts, policy.AnalyticsMinOrders!.Value));
            Assert.Equal("fornecedor único", (await db.RadarDecisions.AsNoTracking().SingleAsync()).Reason);
            Assert.True(await db.AuditEntries.AsNoTracking().AnyAsync(a => a.Entity == nameof(RadarDecision)));
        }
    }

    public void Dispose()
    {
        if (!_used) return;
        if (Postgres is null) { SqliteConnection.ClearAllPools(); try { File.Delete(_file); } catch (IOException) { } return; }
        using var db = New();
        NpgsqlConnection.ClearAllPools();
        db.Database.EnsureDeleted();
    }
}
