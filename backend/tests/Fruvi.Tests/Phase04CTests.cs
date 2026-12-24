using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Api.Pricing;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Motor de precificação e proteção de margem. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04CTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04c-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04c_{Guid.NewGuid():N}";
    private static readonly IPricingEngine Engine = new FruviPricingEngine();
    private static DateOnly Today => PriceListService.Today;

    private FruviDbContext New()
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options);
        var connection = new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString();
        return new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(connection).Options);
    }

    private FruviDbContext Actor()
    {
        var db = New();
        db.ActorId = "u1";
        db.Actor = "equipe: teste";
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

    private static Product Banana(decimal cost = 4.32m, decimal price = 6.08m) =>
        new() { Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = cost, Price = price, MarkupPct = 70m, ImgKey = "banana", Stock = 100 };

    // exemplo do pedido: gateway 5%, demais custos zero CONFIRMADOS, margem mínima 20%
    private static CommercialPolicy Policy(decimal? min = 20m, decimal? fee = 5m) => new()
    {
        SurchargeOnListPct = 35m, PaymentFeePct = fee, TaxPct = 0m, PackagingPerOrder = 0m, LogisticsPerOrder = 0m, OtherCostPerUnit = 0m,
        MinContributionMarginPct = min, PriceRounding = "x.49"
    };

    private async Task<FruviDbContext> Fresh(Product? product = null, CommercialPolicy? policy = null)
    {
        await using (var setup = New())
        {
            await TestDb.PrepareAsync(setup);
            setup.Products.Add(product ?? Banana());
            setup.Suppliers.Add(new Supplier { Name = "Fornecedor Teste", BoxLocation = "Box 000", DefaultDiscountPct = 10 });
            setup.CommercialPolicies.Add(policy ?? Policy());
            await setup.SaveChangesAsync();
        }
        return Actor();
    }

    private static async Task Markets(FruviDbContext db, params (string Store, decimal Price)[] list)
    {
        foreach (var (store, price) in list)
            db.MarketReferences.Add(new MarketReference
            {
                Establishment = store, ProductId = "banana-nanica", ProductName = "Banana nanica", Unit = "kg", Quantity = 1,
                NormalPrice = price, CollectedOn = Today, Source = "teste", Confidence = "high"
            });
        await db.SaveChangesAsync();
    }

    private static async Task<ProductPricing> Row(FruviDbContext db)
    {
        var context = await PricingContext.LoadAsync(db, default);
        return context.Analyze(context.Products.Single(p => p.Id == "banana-nanica"));
    }

    private static PricingCosts Costs(decimal? fee = 5m, decimal? tax = 0m) => new(fee, tax, 0m, 0m, 0m, "cartão");

    // ---------- fórmulas ----------

    [Fact]
    public void Markup_is_not_margin()
    {
        Assert.Equal(50m, PricingGuard.MarkupPct(6m, 4m));
        Assert.Equal(33.33m, PricingGuard.Cents(PricingGuard.GrossMarginPct(6m, 4m)!.Value));
        Assert.Equal(4.32m, PricingGuard.NetCost(4.80m, 10m));
        Assert.Equal(6.48m, PricingGuard.FromList(4.80m, 35m));
        Assert.Null(PricingGuard.MarkupPct(6m, null));
    }

    [Fact]
    public void Main_example_banana()
    {
        var minimum = PricingGuard.Minimum(4.32m, Costs(), 15m, 20m);
        Assert.Equal((5.77m, 5.40m, true, "contribution"), (minimum.Price, minimum.CommercialFloor, minimum.Feasible, minimum.Binding));
        var at = PricingGuard.Scenario(6.49m, 4.32m, Costs());
        Assert.Equal((0.32m, 1.85m, 28.51m, "complete"), (at.Fee, at.Contribution, at.ContributionMarginPct, at.Status));
        Assert.Equal(6.49m, PricingGuard.Round(6.48m, "x.49"));
        Assert.Equal(6.50m, PricingGuard.Round(6.48m, "x.50"));
        Assert.Equal(6.90m, PricingGuard.Round(6.48m, "x.90"));
        Assert.Equal(5.99m, PricingGuard.Round(6.48m, "x.99", down: true));
    }

    [Fact]
    public void Minimum_is_rounded_up_and_checked_again()
    {
        var m = PricingGuard.Minimum(4.33m, Costs(), 15m, 20m);
        Assert.Equal(5.78m, m.Price);
        Assert.True(PricingGuard.SaleMarginPct(m.Price!.Value, 4.33m, Costs()) >= 20m);
        Assert.True(PricingGuard.SaleMarginPct(m.Price.Value - 0.01m, 4.33m, Costs()) < 20m);
    }

    [Fact]
    public void Protected_price_holds_the_margin_with_the_same_cents_as_the_sale()
    {
        // 5,76 parece bastar na conta exata, mas a taxa cobrada é R$ 0,29 e sobra 19,97%
        Assert.True(PricingGuard.SaleMarginPct(5.76m, 4.32m, Costs()) < 20m);
        var minimum = PricingGuard.Minimum(4.32m, Costs(), 15m, 20m);
        var at = PricingGuard.Scenario(minimum.Price!.Value, 4.32m, Costs());
        Assert.Equal((5.77m, 0.29m, 1.16m, 20.10m), (minimum.Price!.Value, at.Fee!.Value, at.Contribution!.Value, at.ContributionMarginPct!.Value));
        for (var price = minimum.Price.Value; price < minimum.Price.Value + 3m; price += 0.01m)
            Assert.True(PricingGuard.SaleMarginPct(price, 4.32m, Costs()) >= 20m, $"margem abaixo em {price}");
    }

    [Fact]
    public void Unknown_cost_or_fee_never_becomes_zero_and_impossible_margin_is_said()
    {
        var noCost = PricingGuard.Minimum(null, Costs(), 15m, 20m);
        Assert.Null(noCost.Price);
        var noFee = PricingGuard.Minimum(4.32m, Costs(fee: null), 15m, 20m);
        Assert.Equal((5.40m, false, (decimal?)null), (noFee.Price, noFee.Complete, noFee.ContributionFloor));
        var scenario = PricingGuard.Scenario(6m, 4m, Costs(fee: null));
        Assert.Null(scenario.Contribution);
        Assert.Contains("taxa do pagamento", scenario.Missing);
        var impossible = PricingGuard.Minimum(4m, Costs(fee: 30m, tax: 40m), 15m, 40m);
        Assert.False(impossible.Feasible);
        Assert.Null(impossible.Price);
        Assert.Equal("loss", PricingGuard.Rate(PricingGuard.Scenario(3m, 4m, Costs()).ContributionMarginPct, PricingGuard.DefaultBands, null).Key);
    }

    [Fact]
    public void Order_costs_are_shared_by_revenue_and_unknown_without_history()
    {
        var policy = Policy();
        policy.PackagingPerOrder = 2m;
        Assert.Null(PricingCosts.From(policy, null, 0m).PackagingPct);
        Assert.Equal(4m, PricingCosts.From(policy, 50m, 0m).PackagingPct);
        policy.LogisticsPerOrder = 5m;
        Assert.Equal(6m, PricingCosts.From(policy, 50m, 2m).LogisticsPct); // só a parte do frete que a loja banca
        policy.CardFeePct = 4m;
        policy.PixFeePct = 1m;
        Assert.Equal(4m, PricingCosts.From(policy, 50m, 0m).FeePct);
    }

    [Fact]
    public void Health_bands_respect_the_approved_minimum()
    {
        var bands = PricingGuard.Bands(null);
        Assert.Equal(["Excelente", "Saudável", "Atenção", "Limite", "Revisão", "Prejuízo", "Pendente"],
            new decimal?[] { 36m, 30m, 25m, 21m, 10m, -1m, null }.Select(m => PricingGuard.Rate(m, bands, null).Label));
        Assert.Equal("review", PricingGuard.Rate(25m, bands, 30m).Key);
        Assert.Equal(bands, PricingGuard.Bands("lixo"));
        Assert.Equal([40m, 30m, 20m, 10m], PricingGuard.Bands("40,30,20,10"));
    }

    [Fact]
    public void Rounding_never_goes_below_the_protected_minimum()
    {
        Assert.Equal(5.99m, PricingGuard.RoundProtected(5.20m, "x.99", 5.76m));
        var options = PricingGuard.RoundingOptions(6.48m, 4.32m, Costs(), 6.00m);
        Assert.False(options.Single(o => o.Price == 5.99m).Allowed);
        Assert.True(options.Single(o => o.Price == 6.49m).Allowed);
        Assert.All(options, o => Assert.NotNull(o.ContributionMarginPct));
    }

    [Fact]
    public void Extra_quantity_needed_keeps_total_contribution()
    {
        Assert.Equal(33.33m, PricingGuard.ExtraQuantityPct(2.00m, 1.50m));
        Assert.Null(PricingGuard.ExtraQuantityPct(2m, -0.5m));
    }

    // ---------- mercado ----------

    private static MarketReference Ref(string store, decimal price, string unit = "kg", decimal quantity = 1, Action<MarketReference>? change = null)
    {
        var r = new MarketReference { Establishment = store, ProductId = "banana-nanica", Unit = unit, Quantity = quantity, NormalPrice = price, CollectedOn = Today, Source = "teste" };
        change?.Invoke(r);
        return r;
    }

    [Fact]
    public void Market_compares_only_equivalents()
    {
        var product = Banana();
        var summary = MarketPriceComparison.Compare(product,
        [
            Ref("Mercado A", 6.99m), Ref("Mercado B", 6.79m), Ref("Mercado C", 6.59m),
            Ref("Antigo", 1m, change: r => r.CollectedOn = Today.AddDays(-40)),
            Ref("Orgânicos", 12m, change: r => r.Classification = "organic"),
            Ref("Atacado", 3m, change: r => r.Wholesale = true),
            Ref("Bandeja", 6m, "g", 500, r => r.Packaging = "tray"),
            Ref("Por unidade", 1m, "un"),
            Ref("Outra", 2m, change: r => r.Variety = "prata"),
            Ref("Clube", 0m, change: r => { r.PromoPrice = 2m; r.PromoCondition = "clube"; })
        ], Today, null);
        Assert.Equal((3, 6.59m, 6.99m, 6.79m, 6.79m), (summary.Count, summary.Min, summary.Max, summary.Average, summary.Median));
        Assert.Equal("below", summary.Position);
        Assert.Equal(12m, summary.Items.Single(i => i.Establishment == "Bandeja").PricePerUnit);
        Assert.All(summary.Items.Where(i => !i.Comparable), i => Assert.NotEqual("", i.Why));
        Assert.Equal(7, summary.Items.Count(i => !i.Comparable));
        Assert.Equal("no_reference", MarketPriceComparison.Compare(product, [], Today, null).Position);
    }

    [Fact]
    public void Market_below_cost_suggests_suspending_without_changing_price()
    {
        var market = MarketPriceComparison.Compare(Banana(), [Ref("Mercado A", 3.99m)], Today, null);
        var costs = new PricingCosts(5m, 0m, 0m, 0m, 0m, "cartão");
        var advice = PricingAdvisor.Recommend(new AdviceInput
        {
            Price = 6.08m, Cost = 4.32m, PreviousCost = null, RulePrice = 6.48m, Costs = costs,
            Minimum = PricingGuard.Minimum(4.32m, costs, 15m, 20m), Market = market, MinContributionPct = 20m
        });
        Assert.Equal(("suspend", 6.08m), (advice.Action, advice.ProposedPrice));
    }

    // ---------- recomendação e aprovação ----------

    [Fact]
    public async Task Recommendation_does_not_change_the_price_until_approved()
    {
        await using var db = await Fresh();
        await Markets(db, ("Mercado A", 6.99m), ("Mercado B", 6.79m), ("Mercado C", 6.59m));
        var list = await PriceListService.CreateAsync(db, new((await db.Suppliers.FirstAsync()).Id, Today, null, "partial", null), "text", "",
            Encoding.UTF8.GetBytes("Banana Nanica kg 4,80"), "text/plain", TableText.FromText("Banana Nanica kg 4,80"), "Texto colado.", default);
        await PriceListService.ApproveAsync(db, list.Id, list.Version, null, "teste", default);
        db.ChangeTracker.Clear();

        var row = await Row(db);
        Assert.Equal((4.80m, 4.32m, 6.48m, 5.77m, 6.49m, "raise"), (row.ListPrice, row.Cost, row.RulePrice, row.Minimum.Price, row.Advice.ProposedPrice, row.Advice.Action));
        Assert.Equal((6.79m, "below", "high"), (row.Market.Median, row.Market.Position, row.Advice.Confidence));

        Assert.Equal((1, 0), await Recommendations.RefreshAsync(db, default));
        Assert.Equal((0, 0), await Recommendations.RefreshAsync(db, default)); // não duplica
        Assert.Equal(6.08m, (await db.Products.AsNoTracking().SingleAsync()).Price);
        var rec = await db.PriceRecommendations.AsNoTracking().SingleAsync();

        var ok = await Recommendations.DecideAsync(db, rec.Id, new("approve"), false, default);
        Assert.Equal((true, "applied", 6.49m), (ok.Ok, ok.Code, ok.Price));
        var again = await Recommendations.DecideAsync(db, rec.Id, new("approve"), false, default);
        Assert.Equal("already_applied", again.Code);

        var history = await db.PriceHistory.AsNoTracking().SingleAsync();
        Assert.Equal((6.08m, 6.49m, "recommendation", "equipe: teste"), (history.PreviousPrice, history.NewPrice, history.Origin, history.By));
        var product = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal(6.49m, product.Price);
        Assert.Equal(50.23m, product.MarkupPct); // markup gravado é o do preço aplicado, não o antigo

        var back = await Recommendations.DecideAsync(db, rec.Id, new("revert"), false, default);
        Assert.Equal((true, "reverted", 6.08m), (back.Ok, back.Code, back.Price));
        Assert.Equal(2, await db.PriceHistory.CountAsync());
        Assert.Equal("already_reverted", (await Recommendations.DecideAsync(db, rec.Id, new("revert"), false, default)).Code);
    }

    [Fact]
    public async Task A_cost_change_invalidates_the_old_suggestion()
    {
        await using var db = await Fresh(Banana(price: 5.00m));
        await Recommendations.RefreshAsync(db, default);
        var rec = await db.PriceRecommendations.AsNoTracking().SingleAsync();
        await ProductEdit.ApplyAsync(db, "banana-nanica", new(Price: 5.00m, Cost: 4.60m), "teste", Engine, default);
        db.ChangeTracker.Clear();
        var outcome = await Recommendations.DecideAsync(db, rec.Id, new("approve"), false, default);
        Assert.Equal((false, "stale"), (outcome.Ok, outcome.Code));
        Assert.Equal(5.75m, (await db.Products.AsNoTracking().SingleAsync()).Price); // a sugestão velha não entrou; o custo novo subiu o preço até a trava de 20%
        Assert.Equal("invalidated", (await db.PriceRecommendations.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Below_minimum_needs_exception_and_unknown_margin_needs_confirmation()
    {
        await using var db = await Fresh(Banana(price: 5.00m));
        await Recommendations.RefreshAsync(db, default);
        var id = (await db.PriceRecommendations.AsNoTracking().SingleAsync()).Id;
        Assert.Equal("below_minimum", (await Recommendations.DecideAsync(db, id, new("approve", 5.50m), false, default)).Code);
        Assert.Equal("below_minimum", (await Recommendations.DecideAsync(db, id, new("approve", 5.50m, AcceptBelowMinimum: true), false, default)).Code);
        Assert.Equal("below_lock", (await Recommendations.DecideAsync(db, id, new("approve", 5.39m, AcceptBelowMinimum: true), true, default)).Code); // nem com autorização
        Assert.True((await Recommendations.DecideAsync(db, id, new("approve", 5.50m, AcceptBelowMinimum: true), true, default)).Ok);

        var policy = await db.CommercialPolicies.SingleAsync();
        policy.PaymentFeePct = null;
        policy.Version++;
        await db.SaveChangesAsync();
        await db.Products.ExecuteUpdateAsync(x => x.SetProperty(p => p.Price, 4.50m)); // preço de antes da trava de 20%
        db.ChangeTracker.Clear();
        await Recommendations.RefreshAsync(db, default);
        var next = (await db.PriceRecommendations.AsNoTracking().SingleAsync(r => r.Status == "pending")).Id;
        Assert.Equal("unknown_margin", (await Recommendations.DecideAsync(db, next, new("approve"), false, default)).Code);
        Assert.True((await Recommendations.DecideAsync(db, next, new("approve", AcceptUnknownMargin: true), false, default)).Ok);
    }

    [Fact]
    public async Task Rejected_suggestion_does_not_come_back_with_the_same_data()
    {
        await using var db = await Fresh(Banana(price: 5.00m));
        await Recommendations.RefreshAsync(db, default);
        var id = (await db.PriceRecommendations.AsNoTracking().SingleAsync()).Id;
        Assert.True((await Recommendations.DecideAsync(db, id, new("reject", Note: "segurar"), false, default)).Ok);
        Assert.Equal((0, 0), await Recommendations.RefreshAsync(db, default));
        Assert.Equal("wrong_status", (await Recommendations.DecideAsync(db, id, new("approve"), false, default)).Code);
    }

    [Fact]
    public async Task Concurrent_approvals_apply_once()
    {
        await using var db = await Fresh(Banana(price: 5.00m));
        await Recommendations.RefreshAsync(db, default);
        var id = (await db.PriceRecommendations.AsNoTracking().SingleAsync()).Id;
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var other = Actor();
            return await Recommendations.DecideAsync(other, id, new("approve"), false, default);
        }));
        Assert.All(outcomes, o => Assert.True(o.Ok));
        Assert.Single(outcomes, o => o.Code == "applied");
        Assert.Equal(1, await db.PriceHistory.CountAsync());
    }

    [Fact]
    public async Task Rules_follow_an_explicit_precedence()
    {
        await using var db = await Fresh();
        var supplier = (await db.Suppliers.FirstAsync()).Id;
        db.ProductCostHistory.Add(new ProductCostHistory { ProductId = "banana-nanica", SupplierId = supplier, Kind = "approved", ListPrice = 4.80m, DiscountPct = 10, Cost = 4.32m, Date = Today });
        db.PricingRules.Add(new PricingRule { Scope = "category", ScopeKey = "frutas", Strategy = "premium", SurchargePct = 50 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(("category", 7.20m), ((await Row(db)).Rule.Scope, (await Row(db)).RulePrice));
        db.PricingRules.Add(new PricingRule { Scope = "supplier", ScopeKey = supplier.ToString(), Strategy = "attraction", SurchargePct = 20 });
        db.PricingRules.Add(new PricingRule { Scope = "product", ScopeKey = "banana-nanica", Strategy = "competitive", SurchargePct = 30 });
        db.PricingRules.Add(new PricingRule { Scope = "product", ScopeKey = "banana-nanica", Strategy = "special", SurchargePct = 70, ValidTo = Today.AddDays(-1) });
        await db.SaveChangesAsync();
        Assert.Equal(("product", 30m), ((await Row(db)).Rule.Scope, (await Row(db)).Rule.SurchargePct));
        db.Campaigns.Add(new Campaign { Id = "c1", Title = "Semana", Active = true, DiscountPct = 5, ProductIdsCsv = "banana-nanica" });
        db.PricingRules.Add(new PricingRule { Scope = "campaign", ScopeKey = "c1", Strategy = "attraction", SurchargePct = 20 });
        await db.SaveChangesAsync();
        Assert.Equal("campaign", (await Row(db)).Rule.Scope);
    }

    [Fact]
    public async Task Markup_stays_consistent_with_the_saved_price()
    {
        await using var db = await Fresh(Banana(cost: 78m, price: 101.79m));
        var saved = await ProductEdit.ApplyAsync(db, "banana-nanica", new(Price: 101.79m, MarkupPct: 70m), "teste", Engine, default);
        Assert.Equal((101.79m, 30.5m), (saved!.Price, saved.MarkupPct));
        var byMarkup = await ProductEdit.ApplyAsync(db, "banana-nanica", new(MarkupPct: 70m), "teste", Engine, default);
        Assert.Equal((132.60m, 70m), (byMarkup!.Price, byMarkup.MarkupPct));
        Assert.Equal(31m, PricingGuard.StoredMarkup(5.90m * 1m, 0m, 31m));
    }

    // ---------- promoção e checkout ----------

    [Fact]
    public async Task Promotion_uses_the_checkout_engine_and_its_floor()
    {
        await using var db = await Fresh(Banana(price: 6.49m));
        var (simple, _) = await PromotionSimulator.RunAsync(db, Engine, new([new("banana-nanica", "1 kg")], Percent: 10), default);
        Assert.Equal((5.84m, 6.49m), (simple!.After.Goods, simple.Before.Goods));
        Assert.True(simple.ExtraQuantityPct > 0);
        var (deep, _) = await PromotionSimulator.RunAsync(db, Engine, new([new("banana-nanica", "1 kg")], Percent: 60), default);
        var product = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal(Engine.ResolveLinePrice(product, "1 kg", [new Campaign { Id = "x", Active = true, DiscountPct = 60, ProductIdsCsv = product.Id }]).UnitPrice, deep!.After.Goods);
        Assert.Contains(deep.Notes, n => n.Contains("limitado pelo piso"));
        Assert.Contains(deep.Notes, n => n.Contains("abaixo do mínimo"));
    }

    [Fact]
    public async Task Simulator_limits_the_discount_exactly_like_checkout()
    {
        await using var db = await Fresh(Banana(price: 6.49m));
        var (off, _) = await PromotionSimulator.RunAsync(db, Engine, new([new("banana-nanica", "1 kg")], Percent: 40), default);
        Assert.Equal(11.09m, off!.MaxSupportableDiscountPct); // o checkout iria a 20%, o mínimo protegido segura em 11,09%

        (await db.CommercialPolicies.SingleAsync()).EnforceContributionFloor = true;
        await db.SaveChangesAsync();
        var (on, _) = await PromotionSimulator.RunAsync(db, Engine, new([new("banana-nanica", "1 kg")], Percent: 40), default);
        var product = await db.Products.AsNoTracking().SingleAsync();
        await ContributionFloors.ApplyAsync(db, [product], default);
        var charged = Engine.ResolveLinePrice(product, "1 kg", [new Campaign { Id = "x", Active = true, DiscountPct = 40, ProductIdsCsv = product.Id }]).UnitPrice;
        Assert.Equal((5.84m, charged, 10.02m), (on!.After.Goods, on.After.Goods, on.MaxSupportableDiscountPct!.Value));
    }

    [Fact]
    public async Task Weight_coupon_and_campaign_do_not_stack_past_the_floor()
    {
        await using var db = await Fresh(Banana(price: 6.49m));
        db.Coupons.Add(new Coupon { Code = "TESTE30", Type = "pct", Value = 0.30m, Active = true });
        db.Campaigns.Add(new Campaign { Id = "c1", Active = true, DiscountPct = 20, ProductIdsCsv = "banana-nanica" });
        await db.SaveChangesAsync();
        var (result, _) = await PromotionSimulator.RunAsync(db, Engine, new([new("banana-nanica", "15 kg")], CouponCode: "TESTE30"), default);
        var floor = (await db.Products.AsNoTracking().SingleAsync()).MaxOffPct;
        Assert.True(result!.After.Goods >= PricingGuard.Cents(6.49m * (1 - floor / 100m) * 15m) - 0.01m);
        var portions = await PromotionSimulator.PortionsAsync(db, Engine, "banana-nanica", default);
        Assert.Equal(["500g", "1 kg", "2 kg", "3 kg", "5 kg", "10 kg", "15 kg"], portions!.Select(p => p.Label));
    }

    [Fact]
    public async Task Contribution_floor_only_blocks_the_store_when_switched_on()
    {
        await using var db = await Fresh(Banana(price: 6.49m));
        var off = await db.Products.AsNoTracking().SingleAsync();
        await ContributionFloors.ApplyAsync(db, [off], default);
        Assert.Null(off.ProtectedFloor);
        var before = off.MaxOffPct; // piso atual: 20% da venda

        var policy = await db.CommercialPolicies.SingleAsync();
        policy.EnforceContributionFloor = true;
        await db.SaveChangesAsync();
        var on = await db.Products.AsNoTracking().SingleAsync();
        await ContributionFloors.ApplyAsync(db, [on], default);
        Assert.Equal(5.77m, on.ProtectedFloor);
        Assert.True(on.MaxOffPct < before);
        var line = Engine.ResolveLinePrice(on, "1 kg", [new Campaign { Id = "x", Active = true, DiscountPct = 50, ProductIdsCsv = on.Id }]);
        Assert.True(line.UnitPrice >= 5.77m);
        Assert.DoesNotContain("protectedFloor", JsonSerializer.Serialize(on, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task Answers_are_structured_and_say_what_is_missing()
    {
        await using var db = await Fresh(Banana(price: 5.00m));
        var answers = await PricingAnswers.AllAsync(db, null, 30m, 10m, default);
        Assert.Equal(["caros", "baratos", "subir", "revisar", "desconto", "margem", "abaixo_minimo", "fornecedor", "custo_desatualizado", "aprovacoes", "vendas_extras"], answers.Select(a => a.Id));
        Assert.Equal("unknown", answers.Single(a => a.Id == "caros").Status);
        Assert.NotEmpty(answers.Single(a => a.Id == "caros").Missing);
        Assert.Single(answers.Single(a => a.Id == "abaixo_minimo").Items);
        Assert.Equal(JsonSerializer.Serialize(answers), JsonSerializer.Serialize(await PricingAnswers.AllAsync(db, null, 30m, 10m, default)));
    }

    [Fact]
    public void Pricing_permissions_by_role()
    {
        string[] pricing = [Permissions.PricingView, Permissions.PricingApprove, Permissions.PricingRules, Permissions.PricingExceptions];
        Assert.All(pricing, p => Assert.Contains(p, Permissions.Roles[Permissions.Owner]));
        Assert.Contains(Permissions.PricingApprove, Permissions.Roles[Permissions.Commercial]);
        Assert.DoesNotContain(Permissions.PricingExceptions, Permissions.Roles[Permissions.Commercial]);
        Assert.All(new[] { Permissions.Operation, Permissions.Support }, role => Assert.Empty(Permissions.Roles[role].Intersect(pricing)));
    }
}
