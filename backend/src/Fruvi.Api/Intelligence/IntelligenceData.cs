using Fruvi.Algorithms.Intelligence;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Money;
using Fruvi.Api.Pricing;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Intelligence;

public sealed record BoxUse(decimal WeeklyDemand, decimal BoxCost, decimal BoxContent, decimal PerUnit, decimal Excess, bool Worth);
public sealed record BuyingRow(string Id, string Name, string Unit, string Supplier, decimal Price, decimal? Cost, DateOnly? CostDate, decimal Sold, BuyingResult Reading,
    decimal? MinOrder, decimal? DeliveryCost, BoxUse? Box, int Problems, int OrdersWithProduct);
public sealed record MarketRow(string Id, string Name, string Unit, string Category, decimal Price, decimal? Cost, decimal? Minimum, decimal? Recommended, string Action, string ActionWhy,
    string CommercialConfidence, decimal? Potential, MarketSummary Market, MarketReading Reading);

/// <summary>
/// Junta os dados uma vez por chamada e só lê o que a pergunta pediu. Reaproveita a central de preços,
/// o financeiro e as cotações: aqui não existe conta de preço própria.
/// </summary>
public sealed class IntelligenceData(FruviDbContext db, PricingContext pricing, FinanceRanges.Range range, CancellationToken ct)
{
    public PricingContext Pricing => pricing;
    public FinanceRanges.Range Range => range;
    public FruviDbContext Db => db;
    public decimal[] Bands { get; } = MarketPosition.Bands(pricing.Policy.MarketBands);
    public int MinStores { get; } = pricing.Policy.MarketMinStores ?? 2;
    public int MinOrders { get; } = pricing.Policy.AnalyticsMinOrders ?? 100;
    public (decimal A, decimal B) Cuts { get; } = AbcCurve.Cuts(pricing.Policy.AbcCuts);
    public List<Product> Active { get; } = pricing.Products.Where(p => p.Active).ToList();
    public Dictionary<string, string> Names { get; } = pricing.Products.ToDictionary(p => p.Id, p => p.Name);

    public static async Task<IntelligenceData> LoadAsync(FruviDbContext db, FinanceRanges.Range? range, CancellationToken ct) =>
        new(db, await PricingContext.LoadAsync(db, ct), range ?? FinanceRanges.Parse("30d", null, null, DateTime.UtcNow)!, ct);

    // ---------- mercado ----------
    private List<ProductPricing>? _rows;
    public List<ProductPricing> Rows => _rows ??= Active.Select(pricing.Analyze).ToList();

    private Dictionary<string, MarketReading>? _readings;
    public Dictionary<string, MarketReading> Readings => _readings ??= Rows.ToDictionary(r => r.Id, r => MarketPosition.Read(r.Market, Bands, pricing.Today, MinStores));

    public List<MarketRow> Market() => Rows.Select(r =>
    {
        var changes = r.Advice.ProposedPrice != r.Price;
        var sold = pricing.Sold30.GetValueOrDefault(r.Id);
        return new MarketRow(r.Id, r.Name, r.Unit, r.Category, r.Price, r.Cost, r.Minimum.Price, changes ? r.Advice.ProposedPrice : null, r.Advice.Action, r.Advice.Reason, r.Advice.Confidence,
            changes && sold > 0m && r.Current.Contribution is { } a && r.Recommended.Contribution is { } b ? PricingGuard.Cents((b - a) * sold) : null, r.Market, Readings[r.Id]);
    }).ToList();

    // ---------- vendas ----------
    private (List<SoldLine> Lines, decimal Loose, int Orders)? _sales;
    public async Task<(List<SoldLine> Lines, decimal Loose, int Orders)> SalesAsync() => _sales ??= await SoldQuantities.LoadAsync(db, range, "sale", ct);

    private Dictionary<string, decimal>? _capital;
    /// <summary>Quanto custou comprar o que foi vendido, pelo custo guardado no dia da venda. Falta um custo = o produto fica sem valor.</summary>
    private async Task<Dictionary<string, decimal>> CapitalAsync()
    {
        if (_capital is not null) return _capital;
        var orders = (await SalesAsync()).Lines.Select(l => l.OrderId).ToHashSet();
        var from = range.From.AddDays(-120).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var entries = (await db.OrderCostEntries.AsNoTracking().Where(e => e.RecordedAtUtc >= from)
            .Select(e => new { e.OrderId, e.ProductId, e.CostQuantity, Cost = e.ConfirmedUnitCost ?? e.ExpectedUnitCost }).ToListAsync(ct)).Where(e => orders.Contains(e.OrderId));
        return _capital = entries.GroupBy(e => e.ProductId).Where(g => g.All(e => e.Cost is not null)).ToDictionary(g => g.Key, g => PricingGuard.Cents(g.Sum(e => e.CostQuantity * e.Cost!.Value)));
    }

    private static decimal? Sum(IEnumerable<decimal?> values)
    {
        var total = 0m;
        foreach (var v in values) { if (v is not { } known) return null; total += known; }
        return total;
    }

    private List<PortfolioItem>? _portfolio;
    /// <summary>Um produto por linha. Com perMeasure, quilo e caixa do mesmo produto ficam separados.</summary>
    public async Task<List<PortfolioItem>> PortfolioAsync(bool perMeasure = false)
    {
        if (!perMeasure && _portfolio is not null) return _portfolio;
        var (lines, _, _) = await SalesAsync();
        var capital = await CapitalAsync();
        // o cadastro não guarda a data de entrada: vale o primeiro custo registrado no último ano
        var age = (await HistoryAsync()).GroupBy(h => h.ProductId).ToDictionary(g => g.Key, g => pricing.Today.DayNumber - g.Min(h => h.Date).DayNumber);
        PortfolioItem Item(string id, string name, string measure, List<SoldLine> l) => new(id, name, PricingGuard.Cents(l.Sum(x => x.Revenue - x.Returned)),
            Sum(l.Select(x => x.Contribution)) is { } c ? PricingGuard.Cents(c) : null, l.Select(x => x.OrderId).Distinct().Count(), measure, l.Sum(x => x.Quantity),
            capital.TryGetValue(id, out var k) ? k : null, age.GetValueOrDefault(id, 9999));
        var by = lines.ToLookup(l => l.ProductId);
        var items = new List<PortfolioItem>();
        // produto tirado do ar depois de vender também conta: a venda aconteceu
        foreach (var id in Active.Select(p => p.Id).Union(by.Select(g => g.Key)))
        {
            var name = Names.GetValueOrDefault(id) ?? by[id].First().Name;
            var groups = by[id].GroupBy(l => l.Measure).OrderByDescending(g => g.Count()).ToList();
            if (perMeasure && groups.Count > 0) items.AddRange(groups.Select(g => Item(id, name, g.Key, g.ToList())));
            else items.Add(Item(id, name, groups.FirstOrDefault()?.Key ?? "", by[id].ToList()));
        }
        if (!perMeasure) _portfolio = items;
        return items;
    }

    public async Task<IReadOnlyList<AbcResult>> AbcAsync(string criterion) =>
        AbcCurve.Classify(await PortfolioAsync(criterion == "quantity"), criterion, Cuts.A, Cuts.B);

    private Dictionary<string, Dictionary<string, string>>? _classes;
    /// <summary>critério → produto → classe.</summary>
    public async Task<Dictionary<string, Dictionary<string, string>>> ClassesAsync()
    {
        if (_classes is not null) return _classes;
        var all = new Dictionary<string, Dictionary<string, string>>();
        foreach (var c in new[] { "revenue", "contribution", "orders" })
            all[c] = (await AbcAsync(c))[0].Rows.ToDictionary(r => r.ProductId, r => r.Class);
        return _classes = all;
    }

    private BasketResult? _basket;
    public async Task<BasketResult> BasketAsync()
    {
        if (_basket is not null) return _basket;
        var (lines, _, _) = await SalesAsync();
        var baskets = lines.GroupBy(l => l.OrderId).Select(g => new Basket(
            g.GroupBy(l => l.ProductId).ToDictionary(p => p.Key, p => Sum(p.Select(l => l.Contribution))), g.Sum(l => l.Revenue - l.Returned))).ToList();
        return _basket = BasketAnalysis.Analyze(baskets, MinOrders, Math.Max(5, MinOrders / 20));
    }

    // ---------- compra ----------
    private List<ProductCostHistory>? _history;
    /// <summary>Custos aprovados do último ano, só as colunas usadas.</summary>
    private async Task<List<ProductCostHistory>> HistoryAsync()
    {
        var from = pricing.Today.AddDays(-365);
        return _history ??= await db.ProductCostHistory.AsNoTracking().Where(h => h.Kind != "purchase" && h.Date >= from).OrderBy(h => h.Id)
            .Select(h => new ProductCostHistory { Id = h.Id, ProductId = h.ProductId, SupplierId = h.SupplierId, Date = h.Date, Cost = h.Cost }).ToListAsync(ct);
    }

    private List<BuyingRow>? _buying;
    public async Task<List<BuyingRow>> BuyingAsync()
    {
        if (_buying is not null) return _buying;
        var history = (await HistoryAsync()).ToLookup(h => h.ProductId);
        var quotes = (await Insights.QuotesAsync(db, null, ct)).ToLookup(q => q.ProductId);
        var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var terms = new Dictionary<int, (decimal? Min, decimal? Delivery)>();
        foreach (var s in suppliers.Values)
        {
            var t = await PriceListService.TermsAsync(db, s, pricing.Today, ct);
            terms[s.Id] = (t.MinOrder, t.Delivery);
        }
        var orders = (await SalesAsync()).Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Select(l => l.OrderId).Distinct().Count());
        var start = range.From.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var problems = await db.FinancialAdjustments.AsNoTracking()
            .Where(a => a.CreatedAtUtc >= start && a.Status != "void" && a.ProductId != "" && (a.Kind == "unavailable" || a.Kind == "missing" || a.Kind == "return" || a.Kind == "weight"))
            .GroupBy(a => a.ProductId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        return _buying = Active.Select(p =>
        {
            var row = Rows.First(r => r.Id == p.Id);
            var info = pricing.Costs.GetValueOrDefault(p.Id);
            var mine = info?.SupplierId ?? 0;
            // outra cotação só vale se é de fornecedor ativo, recente e com a entrega informada como zero ou já conhecida
            var other = quotes[p.Id].Where(q => q.SupplierId != mine && suppliers.GetValueOrDefault(q.SupplierId) is { Active: true }
                    && terms[q.SupplierId].Delivery is not null && pricing.Today.DayNumber - q.Date.DayNumber <= 30).MinBy(q => q.NetCost);
            var sold = pricing.Sold30.GetValueOrDefault(p.Id);
            var reading = BuyingAnalysis.Analyze(new BuyingInput
            {
                Today = pricing.Today, Price = p.Price, Cost = row.Cost, Costs = pricing.Variable, TargetMarginPct = row.Rule.MinContributionPct, FloorMarkupPct = pricing.Policy.FloorMarkupPct,
                History = history[p.Id].Select(h => new CostPoint(h.Date, h.Cost, h.SupplierId)).ToList(), BestOtherQuote = other?.NetCost, BestOtherSupplier = other?.Supplier ?? "",
                Wholesale = Wholesale(p), SoldInPeriod = sold
            });
            var box = quotes[p.Id].FirstOrDefault(q => q.SupplierId == mine && q.BoxNet is > 0m && q.BoxContent is > 0m);
            BoxUse? use = null;
            if (box is not null && sold > 0m)
            {
                var weekly = PricingGuard.Cents(sold * 7m / 30m);
                if (weekly > 0m)
                {
                    var advice = PurchasingMath.Box(weekly, box.HasLoose ? box.NetCost : null, box.BoxNet!.Value, box.BoxContent!.Value);
                    use = new(weekly, box.BoxNet.Value, box.BoxContent.Value, advice.BoxUnitCost, advice.Excess, advice.RecommendBox);
                }
            }
            return new BuyingRow(p.Id, p.Name, p.Unit, suppliers.GetValueOrDefault(mine)?.Name ?? p.Supplier, p.Price, row.Cost, info?.Date, sold, reading,
                terms.TryGetValue(mine, out var t1) ? t1.Min : null, terms.TryGetValue(mine, out var t2) ? t2.Delivery : null, use, problems.GetValueOrDefault(p.Id), orders.GetValueOrDefault(p.Id));
        }).ToList();
    }

    /// <summary>Preço de atacado é referência de compra. O varejo nunca entra aqui, nem este entra na comparação de venda.</summary>
    private List<WholesalePrice> Wholesale(Product p)
    {
        var days = pricing.Policy.MarketValidityDays ?? MarketPriceComparison.DefaultValidityDays;
        return pricing.References.Where(r => r.Wholesale && r.ProductId == p.Id && r.NormalPrice > 0m && r.CollectedOn.DayNumber + 60 >= pricing.Today.DayNumber
                && (r.ValidUntil is { } until ? until >= pricing.Today : r.CollectedOn.DayNumber + days >= pricing.Today.DayNumber) && Equivalence.Of(p, r).Grade != "D")
            .Select(r => (r, Unit: MarketPriceComparison.PerProductUnit(p, r.Unit, r.Quantity, r.NormalPrice).Price)).Where(x => x.Unit is not null)
            .Select(x => new WholesalePrice(x.r.Establishment, x.r.Region, x.Unit!.Value, x.r.CollectedOn)).ToList();
    }

    /// <summary>Quanto cada fornecedor mudou em 30 dias, em média dos produtos dele.</summary>
    public async Task<List<(int Id, string Name, decimal AveragePct, int Products, List<(string Product, decimal Pct)> Worst)>> SupplierChangesAsync()
    {
        var from = pricing.Today.AddDays(-30);
        var names = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return (await HistoryAsync()).GroupBy(h => (h.SupplierId, h.ProductId)).Where(g => Names.ContainsKey(g.Key.ProductId)).Select(g =>
        {
            var before = g.LastOrDefault(h => h.Date <= from) ?? g.First();
            var now = g.Last();
            return (g.Key.SupplierId, g.Key.ProductId, Pct: before.Cost > 0m && now.Id != before.Id ? PricingGuard.Cents((now.Cost / before.Cost - 1m) * 100m) : 0m);
        }).GroupBy(x => x.SupplierId).Where(g => g.Key > 0).Select(g => (g.Key, names.GetValueOrDefault(g.Key, ""), PricingGuard.Cents(g.Average(x => x.Pct)), g.Count(),
            g.Where(x => x.Pct > 0m).OrderByDescending(x => x.Pct).Take(5).Select(x => (Names[x.ProductId], x.Pct)).ToList())).OrderByDescending(x => x.Item3).ToList();
    }

    // ---------- radar e etiquetas ----------
    private IReadOnlyList<Opportunity>? _radar;
    public async Task<IReadOnlyList<Opportunity>> RadarAsync()
    {
        if (_radar is not null) return _radar;
        var buying = (await BuyingAsync()).ToDictionary(b => b.Id);
        var classes = await ClassesAsync();
        var quadrants = AbcCurve.Matrix(await PortfolioAsync()).Cells.ToDictionary(c => c.ProductId, c => c.Quadrant);
        var middle = range.From.AddDays(range.Days / 2);
        var orders = (await SalesAsync()).Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => (Before: g.Where(l => l.Day < middle).Select(l => l.OrderId).Distinct().Count(),
            Recent: g.Where(l => l.Day >= middle).Select(l => l.OrderId).Distinct().Count()));
        var since = DateTime.UtcNow.AddDays(-30);
        var seen = await db.ShopEvents.AsNoTracking().Where(e => e.OccurredAtUtc >= since && e.EventType == "impression" && e.ProductId != null)
            .GroupBy(e => e.ProductId!).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var supplierChange = (await SupplierChangesAsync()).ToDictionary(s => s.Id, s => s.AveragePct);
        // com pouca venda as classes existem, mas não sustentam conclusão
        var enough = (await SalesAsync()).Orders >= MinOrders;
        return _radar = OpportunityRadar.Build(Rows.Select(r =>
        {
            var b = buying[r.Id].Reading;
            var o = orders.GetValueOrDefault(r.Id);
            return new RadarProduct
            {
                Id = r.Id, Name = r.Name, Price = r.Price, Cost = r.Cost, PreviousCost = r.PreviousCost, CostDate = r.CostDate, Minimum = r.Minimum.Price, MaxDiscountPct = r.MaxDiscountPct,
                Sold30 = pricing.Sold30.GetValueOrDefault(r.Id), Market = Readings[r.Id], Median = r.Market.Median,
                NewestReference = r.Market.Items.Count > 0 ? r.Market.Items.Max(i => i.CollectedOn) : null, Buying = b,
                OrdersClass = enough ? classes["orders"].GetValueOrDefault(r.Id, "") : "", ContributionClass = enough ? classes["contribution"].GetValueOrDefault(r.Id, "") : "",
                Quadrant = enough ? quadrants.GetValueOrDefault(r.Id, "") : "", OrdersBefore = o.Before, OrdersRecent = o.Recent,
                Impressions = seen.Count == 0 ? null : seen.GetValueOrDefault(r.Id), CostChange30Pct = b.ChangePct.GetValueOrDefault(30),
                SupplierChange30Pct = pricing.Costs.GetValueOrDefault(r.Id) is { } info && supplierChange.TryGetValue(info.SupplierId, out var usual) ? usual : null
            };
        }).ToList(), pricing.Variable, Bands, await BasketAsync(), Names, pricing.Today);
    }

    public sealed record StrategyRow(string Id, string Name, string Current, string CurrentLabel, bool SetByTeam, StrategyReading Reading, string SuggestedLabel, decimal? SuggestedPrice, decimal? MonthlyImpact);

    public async Task<List<StrategyRow>> StrategiesAsync()
    {
        var classes = await ClassesAsync();
        var portfolio = (await PortfolioAsync()).ToDictionary(p => p.ProductId);
        var quadrants = AbcCurve.Matrix(portfolio.Values.ToList()).Cells.ToDictionary(c => c.ProductId, c => c.Quadrant);
        var pairs = (await BasketAsync()).Pairs;
        var (lines, _, total) = await SalesAsync();
        var ids = lines.Select(l => l.OrderId).Distinct().ToList();
        var buyers = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id) && o.UserId != "").Select(o => new { o.Id, o.UserId }).ToDictionaryAsync(o => o.Id, o => o.UserId, ct);
        var first = await db.Orders.AsNoTracking().OrderBy(o => o.CreatedAtUtc).Select(o => (DateTime?)o.CreatedAtUtc).FirstOrDefaultAsync(ct);
        var days = first is { } f ? pricing.Today.DayNumber - FinanceRanges.Day(f).DayNumber : 0;
        var repeat = lines.Where(l => buyers.ContainsKey(l.OrderId)).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g =>
        {
            var people = g.Select(l => l.OrderId).Distinct().GroupBy(o => buyers[o]).Select(x => x.Count()).ToList();
            return (People: people.Count, Pct: Math.Round(people.Count(n => n > 1) * 100m / people.Count, 1));
        });
        return Rows.Select(r =>
        {
            var again = repeat.TryGetValue(r.Id, out var x) ? x : (People: 0, Pct: 0m);
            var reading = ProductTags.Read(new(r.Name, portfolio.GetValueOrDefault(r.Id)?.Orders ?? 0, total, MinOrders, classes["revenue"].GetValueOrDefault(r.Id, ""),
                classes["contribution"].GetValueOrDefault(r.Id, ""), classes["orders"].GetValueOrDefault(r.Id, ""), quadrants.GetValueOrDefault(r.Id, ""), again.People,
                again.People > 0 ? again.Pct : null, pairs.Where(p => p.A == r.Id || p.B == r.Id).ToList(), Readings[r.Id], r.Current.ContributionMarginPct, days,
                ResearchQuality.Plain(r.Name) is var n && (n.Contains("descascad") || n.Contains("picad") || n.Contains("higienizad") || n.Contains("cortad"))));
            var (key, label, pct) = PricingGuard.Strategies.FirstOrDefault(s => s.Key == reading.Suggested);
            decimal? price = key is not null && key != r.Rule.Strategy && r.ListPrice is { } list ? PricingGuard.Cents(PricingGuard.FromList(list, pct)) : null;
            if (price is { } wanted && r.Minimum.Price is { } low && wanted < low) price = low;
            var sold = pricing.Sold30.GetValueOrDefault(r.Id);
            return new StrategyRow(r.Id, r.Name, r.Rule.Strategy, r.Rule.Label, r.Rule.Id > 0, reading, label ?? "", price,
                price is { } p1 && sold > 0m && PricingGuard.Scenario(p1, r.Cost, pricing.Variable).Contribution is { } a && r.Current.Contribution is { } c ? PricingGuard.Cents((a - c) * sold) : null);
        }).ToList();
    }

    // ---------- simulador ----------
    public List<StrategyProduct> ForSimulation(IEnumerable<ProductPricing> rows) => rows.Select(r => new StrategyProduct(r.Id, r.Name, r.Price, r.Cost, r.ListPrice, r.DiscountPct,
        r.Rule.SurchargePct, r.Rule.MinContributionPct, Readings[r.Id].Key is "insufficient" or "expired" ? null : r.Market.Median, pricing.Sold30.GetValueOrDefault(r.Id))).ToList();

    /// <summary>Os quatro cenários do dia a dia. Números de partida, editáveis na tela.</summary>
    public IReadOnlyList<StrategyScenario> Presets() =>
    [
        new() { Name = $"A · {pricing.Policy.SurchargeOnListPct:0.#}% em todos", Mode = "surcharge", SurchargePct = pricing.Policy.SurchargeOnListPct },
        new() { Name = "B · Regra de cada produto", Mode = "rules" },
        new() { Name = "C · Seguir o mercado com mínimo", Mode = "market", MarketOffsetPct = Bands[1] },
        new() { Name = "D · Personalizado" }
    ];

    public StrategyResult Simulate(StrategyScenario s, IReadOnlyList<StrategyProduct>? products = null) =>
        StrategySimulator.Run(products ?? ForSimulation(Rows), s, pricing.Variable, pricing.Policy.FloorMarkupPct, pricing.Policy.PriceRounding ?? "exact", Bands);

    // ---------- reação ao preço ----------
    /// <summary>História de um produto em blocos de até 7 dias com o mesmo preço. Só este produto é lido do banco.</summary>
    public async Task<(ElasticityResult Result, List<PricePoint> Points, List<string> Limits)> ElasticityAsync(Product p, int days)
    {
        var from = pricing.Today.AddDays(-days);
        var fromUtc = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var changes = (await db.PriceHistory.AsNoTracking().Where(h => h.ProductId == p.Id && h.AtUtc >= fromUtc).OrderBy(h => h.Id).ToListAsync(ct))
            .Select(h => (Day: FinanceRanges.Day(h.AtUtc), h.PreviousPrice, h.NewPrice)).ToList();
        var sold = await (from e in db.OrderCostEntries.AsNoTracking() join o in db.Orders.AsNoTracking() on e.OrderId equals o.Id
                where e.ProductId == p.Id && o.CreatedAtUtc >= fromUtc && o.Stage != Fruvi.Domain.Enums.OrderStage.Recusado
                    && o.PaymentStatus != "pending" && o.PaymentStatus != "expired" && o.PaymentStatus != "refunded" && o.PaymentStatus != "cancelled"
                select new { o.CreatedAtUtc, e.CostQuantity, e.ListPrice, e.Quantity, e.DiscountAmount }).ToListAsync(ct);
        var first = sold.Count > 0 ? sold.Min(s => FinanceRanges.Day(s.CreatedAtUtc)) : pricing.Today;
        if (first > from) from = first;
        var byDay = sold.GroupBy(s => FinanceRanges.Day(s.CreatedAtUtc)).ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.CostQuantity), Full: g.Sum(x => x.ListPrice * x.Quantity), Off: g.Sum(x => x.DiscountAmount)));
        var points = new List<PricePoint>();
        var price = changes.Count > 0 ? changes[0].PreviousPrice : p.Price;
        var start = from;
        void Close(DateOnly end)
        {
            for (var a = start; a < end; a = a.AddDays(7))
            {
                var b = a.AddDays(7) < end ? a.AddDays(7) : end;
                var length = b.DayNumber - a.DayNumber;
                decimal qty = 0m, full = 0m, off = 0m;
                for (var d = a; d < b; d = d.AddDays(1)) if (byDay.TryGetValue(d, out var x)) { qty += x.Qty; full += x.Full; off += x.Off; }
                points.Add(new(price, qty / length, length, full > 0m && off * 100m / full >= 5m));
            }
        }
        foreach (var c in changes)
        {
            // o dia da troca tem os dois preços: fica de fora
            if (c.Day > start) Close(c.Day);
            price = c.NewPrice; start = c.Day.AddDays(1);
        }
        Close(pricing.Today);
        return (PriceResponse.Observe(points), points, ["Não separa estação do ano nem feriado.", "Dias em que o produto ficou indisponível contam como dia sem venda.",
            "Blocos com 5% ou mais de desconto (campanha ou cupom) ficam de fora."]);
    }
}
