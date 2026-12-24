using Fruvi.Algorithms.Intelligence;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Intelligence;
using Fruvi.Api.Pricing;
using Fruvi.Api.Purchasing;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Inteligência comercial. Só leitura e simulação; a única gravação é a decisão do radar e as faixas da política.</summary>
public static class IntelligenceEndpoints
{
    public sealed record Scope(string? Kind, string? Value, List<string>? Ids, decimal? MarginBelowPct);
    public sealed record SimulateRequest(Scope? Scope, List<StrategyScenario>? Scenarios, bool Details = true);
    public sealed record SettingsRequest(int? Version, string? MarketBands, int? MarketMinStores, string? AbcCuts, int? AnalyticsMinOrders);

    private static IResult Bad(string error) => Results.BadRequest(new { error });
    private static FinanceRanges.Range? Period(string? range, DateOnly? from, DateOnly? to) => FinanceRanges.Parse(range, from, to, DateTime.UtcNow);
    private static object View(FinanceRanges.Range r) => new { r.From, r.To, r.Label, r.Days };

    public static IEndpointRouteBuilder MapIntelligenceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/pricing/intelligence").WithTags("Intelligence").RequireAuthorization("AdminOnly")
            .RequirePermission(Permissions.PricingView).RequirePermission(Permissions.CostsView);

        group.MapGet("/market", async (FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            return Results.Ok(new { asOfUtc = DateTime.UtcNow, bands = d.Bands, demoBands = d.Pricing.Policy.MarketBands is null, minStores = d.MinStores, rows = d.Market(), missing = d.Pricing.Variable.Missing });
        });

        group.MapGet("/buying", async (FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            var rows = await d.BuyingAsync();
            return Results.Ok(new
            {
                asOfUtc = DateTime.UtcNow, period = View(d.Range), rows, missing = d.Pricing.Variable.Missing,
                suppliers = (await d.SupplierChangesAsync()).Select(s => new { s.Name, s.AveragePct, s.Products, worst = s.Worst.Select(w => new { name = w.Product, pct = w.Pct }) }),
                savingInPeriod = rows.Sum(r => r.Reading.SavingInPeriod ?? 0m)
            });
        }).RequirePermission(Permissions.SuppliersView);

        group.MapGet("/abc", async (string? criterion, string? range, DateOnly? from, DateOnly? to, FruviDbContext db, CancellationToken ct) =>
        {
            if (Period(range, from, to) is not { } period) return Bad("Período inválido.");
            if (!AbcCurve.Criteria.Contains(criterion ??= "contribution")) return Bad("Critério desconhecido.");
            var d = await IntelligenceData.LoadAsync(db, period, ct);
            var (_, loose, orders) = await d.SalesAsync();
            return Results.Ok(new
            {
                asOfUtc = DateTime.UtcNow, period = View(period), criterion, cuts = new { a = d.Cuts.A, b = d.Cuts.B }, demoCuts = d.Pricing.Policy.AbcCuts is null, orders, minOrders = d.MinOrders,
                enough = orders >= d.MinOrders, looseReturns = loose, curves = await d.AbcAsync(criterion), matrix = AbcCurve.Matrix(await d.PortfolioAsync())
            });
        }).RequirePermission(Permissions.FinanceView);

        // os pedidos por trás do número, sem dado do cliente
        group.MapGet("/abc/orders", async (string productId, string? range, DateOnly? from, DateOnly? to, FruviDbContext db, CancellationToken ct) =>
        {
            if (Period(range, from, to) is not { } period) return Bad("Período inválido.");
            var d = await IntelligenceData.LoadAsync(db, period, ct);
            var lines = (await d.SalesAsync()).Lines.Where(l => l.ProductId == productId).GroupBy(l => l.OrderId).Select(g => new
            {
                orderId = g.Key, g.First().Day, quantity = g.Sum(l => l.Quantity), g.First().Measure, revenue = g.Sum(l => l.Revenue - l.Returned),
                contribution = g.Any(l => l.Contribution is null) ? null : g.Sum(l => l.Contribution)
            }).OrderByDescending(x => x.Day).ThenByDescending(x => x.orderId).ToList();
            return Results.Ok(new { total = lines.Count, orders = lines.Take(200) });
        }).RequirePermission(Permissions.FinanceView);

        group.MapGet("/strategies", async (string? range, FruviDbContext db, CancellationToken ct) =>
        {
            if (Period(range ?? "90d", null, null) is not { } period) return Bad("Período inválido.");
            var d = await IntelligenceData.LoadAsync(db, period, ct);
            return Results.Ok(new { asOfUtc = DateTime.UtcNow, period = View(period), orders = (await d.SalesAsync()).Orders, minOrders = d.MinOrders, rows = await d.StrategiesAsync() });
        }).RequirePermission(Permissions.FinanceView);

        group.MapGet("/basket", async (string? range, DateOnly? from, DateOnly? to, FruviDbContext db, CancellationToken ct) =>
        {
            if (Period(range ?? "90d", from, to) is not { } period) return Bad("Período inválido.");
            var d = await IntelligenceData.LoadAsync(db, period, ct);
            var b = await d.BasketAsync();
            string Name(string id) => d.Names.GetValueOrDefault(id, id);
            return Results.Ok(new
            {
                asOfUtc = DateTime.UtcNow, period = View(period), b.Orders, b.MultiItem, b.Enough, b.Reason, minOrders = d.MinOrders,
                pairs = b.Pairs.Select(p => new { p.A, p.B, nameA = Name(p.A), nameB = Name(p.B), p.Orders, p.SupportPct, p.ConfidencePct, p.Lift, p.Contribution, p.Evidence }),
                items = b.Items.Take(60).Select(i => new { i.ProductId, name = Name(i.ProductId), i.Orders, i.AverageTicketWith, i.AverageTicketWithout }),
                note = "Mostra o que sai junto. Não prova que um produto causa a venda do outro."
            });
        }).RequirePermission(Permissions.FinanceView);

        group.MapGet("/price-response/{id}", async (string id, int? days, FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            if (d.Rows.FirstOrDefault(r => r.Id == id) is not { } row) return Results.NotFound(new { error = "Produto não encontrado." });
            var window = Math.Clamp(days ?? 180, 30, 365);
            var (observed, points, limits) = await d.ElasticityAsync(d.Active.First(p => p.Id == id), window);
            var sold = d.Pricing.Sold30.GetValueOrDefault(id);
            object Step(decimal pct)
            {
                var price = PricingGuard.Cents(row.Price * (1m + pct / 100m));
                var s = PricingGuard.Scenario(price, row.Cost, d.Pricing.Variable);
                var even = PriceResponse.Equilibrium(sold, row.Current.Contribution, s.Contribution);
                return new { pct, price, s.Contribution, marginPct = s.ContributionMarginPct, need = sold > 0m ? even.RequiredQuantity : null, even.ChangePct, even.Text, belowMinimum = row.Minimum.Price is { } m && price < m };
            }
            return Results.Ok(new
            {
                kinds = new { math = "conta exata", observed = "medida do passado" }, row.Id, row.Name, row.Price, row.Cost, minimum = row.Minimum.Price, row.MaxDiscountPct, sold30 = sold,
                steps = new[] { -20m, -15m, -10m, -5m, 5m, 10m, 15m }.Select(Step), observed, points, days = window, limits, missing = d.Pricing.Variable.Missing
            });
        });

        group.MapGet("/strategies/presets", async (FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            return Results.Ok(new
            {
                presets = d.Presets(), modes = StrategySimulator.Modes, roundings = PricingGuard.RoundingModes, d.Pricing.Variable, missing = d.Pricing.Variable.Missing,
                categories = d.Active.Select(p => p.Category).Distinct().Order(), strategies = PricingGuard.Strategies.Select(s => new { key = s.Key, label = s.Label }),
                suppliers = d.Rows.Select(r => r.Supplier).Where(s => s.Length > 0).Distinct().Order()
            });
        }).RequirePermission(Permissions.FinanceView);

        group.MapPost("/strategies/simulate", async (SimulateRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (req.Scenarios is not { Count: > 0 and <= 6 } scenarios) return Bad("Envie de 1 a 6 cenários.");
            foreach (var s in scenarios) if (Invalid(s) is { } error) return Bad(error);
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            var chosen = Pick(d, req.Scope);
            if (chosen is null) return Bad("Escolha quais produtos entram.");
            if (chosen.Count == 0) return Bad("Nenhum produto entra nesse filtro.");
            var products = d.ForSimulation(chosen);
            var results = scenarios.Select(s => d.Simulate(s, products)).ToList();
            return Results.Ok(new
            {
                asOfUtc = DateTime.UtcNow, period = View(d.Range), products = products.Count, policyVersion = d.Pricing.Policy.Version,
                results = req.Details ? results : results.Select(r => r with { Rows = [] }).ToList(),
                assumptions = new[]
                {
                    "A quantidade vendida fica igual à dos últimos 30 dias nos dois lados. O cliente pode reagir ao preço: isto não é previsão.",
                    "Produto sem venda, sem custo ou com taxa faltando aparece na lista, mas fora do total.",
                    "Nada foi gravado e nenhum preço mudou."
                }
            });
        }).RequirePermission(Permissions.FinanceView);

        group.MapGet("/radar", async (bool? all, FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            var decided = await RadarStore.LatestAsync(db);
            var pending = (await db.PriceRecommendations.AsNoTracking().Where(r => r.Status == "pending" || r.Status == "postponed" || r.Status == "review").Select(r => r.ProductId).ToListAsync(ct)).ToHashSet();
            var list = await d.RadarAsync();
            var open = list.Where(o => !RadarStore.Hides(decided.GetValueOrDefault(o.Key), o)).ToList();
            return Results.Ok(new
            {
                asOfUtc = DateTime.UtcNow, period = View(d.Range), orders = (await d.SalesAsync()).Orders, minOrders = d.MinOrders, missing = d.Pricing.Variable.Missing,
                counts = open.GroupBy(o => o.Kind).ToDictionary(g => g.Key, g => g.Count()), kinds = list.Select(o => new { o.Kind, o.Title }).Distinct(),
                open = open.Select(o => new { item = o, inApprovalBox = pending.Contains(o.ProductId) }),
                decided = all == true ? await db.RadarDecisions.AsNoTracking().OrderByDescending(x => x.Id).Take(50).ToListAsync(ct) : null
            });
        }).RequirePermission(Permissions.FinanceView).RequirePermission(Permissions.SuppliersView);

        group.MapPost("/radar/decide", async (RadarStore.Decision req, FruviDbContext db, CancellationToken ct) =>
        {
            var d = await IntelligenceData.LoadAsync(db, null, ct);
            var (error, conflict, saved) = await RadarStore.DecideAsync(d, req, ct);
            return error is null ? Results.Ok(saved) : conflict ? Results.Conflict(new { error }) : Bad(error);
        }).RequirePermission(Permissions.FinanceView).RequirePermission(Permissions.SuppliersView).RequirePermission(Permissions.PricingApprove);

        group.MapGet("/answers/index", () => Results.Ok(IntelligenceAnswers.Index()));

        group.MapGet("/answers", async (string? id, string? productId, decimal? discount, string? range, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            if (Period(range, null, null) is not { } period) return Bad("Período inválido.");
            if (discount is <= 0m or > 90m) return Bad("Desconto entre 0% e 90%.");
            var d = await IntelligenceData.LoadAsync(db, period, ct);
            if (productId is not null && !d.Names.ContainsKey(productId)) return Results.NotFound(new { error = "Produto não encontrado." });
            var answers = await IntelligenceAnswers.RunAsync(d, id, new(productId, discount ?? 10m), ctx.Can);
            return answers is null ? Results.NotFound(new { error = "Pergunta desconhecida." }) : Results.Ok(answers);
        });

        group.MapGet("/settings", async (FruviDbContext db, CancellationToken ct) =>
        {
            var p = await PriceListService.PolicyAsync(db, ct);
            return Results.Ok(new { p.Version, p.MarketBands, bands = MarketPosition.Bands(p.MarketBands), p.MarketMinStores, p.AbcCuts, cuts = AbcCurve.Cuts(p.AbcCuts).ToString(), p.AnalyticsMinOrders, p.UpdatedBy, p.UpdatedAtUtc });
        });

        group.MapPatch("/settings", async (SettingsRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var p = await db.CommercialPolicies.FirstOrDefaultAsync(ct);
            if (p is null) db.CommercialPolicies.Add(p = new CommercialPolicy());
            else if (req.Version != p.Version) return Results.Conflict(new { error = "A política mudou. Recarregue." });
            if (req.MarketBands is { Length: > 0 } && MarketPosition.Parse(req.MarketBands) is null) return Bad("Faixas: quatro números em ordem, por exemplo -12,-3,5,15.");
            if (req.AbcCuts is { Length: > 0 } && AbcCurve.Parse(req.AbcCuts) is null) return Bad("Cortes: dois números em ordem, por exemplo 80,95.");
            if (req.MarketMinStores is < 1 or > 20) return Bad("Entre 1 e 20 lojas.");
            if (req.AnalyticsMinOrders is < 20 or > 100_000) return Bad("Entre 20 e 100.000 pedidos.");
            if (req.MarketBands is not null) p.MarketBands = req.MarketBands.Length == 0 ? null : req.MarketBands.Replace(" ", "");
            if (req.AbcCuts is not null) p.AbcCuts = req.AbcCuts.Length == 0 ? null : req.AbcCuts.Replace(" ", "");
            p.MarketMinStores = req.MarketMinStores ?? p.MarketMinStores;
            p.AnalyticsMinOrders = req.AnalyticsMinOrders ?? p.AnalyticsMinOrders;
            p.Version++;
            (p.UpdatedBy, p.UpdatedAtUtc) = (db.Actor, DateTime.UtcNow);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "A política mudou. Recarregue." }); }
            return Results.Ok(new { p.Version });
        }).RequirePermission(Permissions.PricingRules);

        return app;
    }

    private static List<ProductPricing>? Pick(IntelligenceData d, Scope? scope) => (scope?.Kind ?? "all") switch
    {
        "all" => d.Rows,
        "category" => d.Rows.Where(r => string.Equals(r.Category, scope!.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
        "supplier" => d.Rows.Where(r => string.Equals(r.Supplier, scope!.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
        "strategy" => d.Rows.Where(r => r.Rule.Strategy == scope!.Value).ToList(),
        "products" when scope!.Ids is { Count: > 0 and <= 1000 } ids => d.Rows.Where(r => ids.Contains(r.Id)).ToList(),
        "margin_below" when scope!.MarginBelowPct is { } pct => d.Rows.Where(r => r.Current.ContributionMarginPct < pct).ToList(),
        "above_market" => d.Rows.Where(r => d.Readings[r.Id].Key is "above" or "very_above").ToList(),
        _ => null
    };

    private static string? Invalid(StrategyScenario s)
    {
        if (!StrategySimulator.Modes.Contains(s.Mode)) return "Tipo de cenário desconhecido.";
        if (s.Name is not { Length: > 0 and <= 80 }) return "Dê um nome ao cenário.";
        if (s.Rounding is not null && !PricingGuard.RoundingModes.Contains(s.Rounding)) return "Arredondamento desconhecido.";
        if (s.SurchargePct is < 0m or > 500m || s.SurchargeByProduct?.Values.Any(v => v is < 0m or > 500m) == true) return "Acréscimo entre 0% e 500%.";
        if (s.SupplierDiscountPct is < 0m or > 95m) return "Desconto de compra entre 0% e 95%.";
        if (s.ListChangePct is < -90m or > 500m) return "Mudança da tabela entre −90% e 500%.";
        if (s.PriceChangePct is < -90m or > 500m || s.MarketOffsetPct is < -90m or > 500m) return "Mudança de preço entre −90% e 500%.";
        if (s.DiscountPct is < 0m or > 95m) return "Desconto entre 0% e 95%.";
        if (s.FeePct is < 0m or > 50m || s.TaxPct is < 0m or > 60m || s.OtherPerUnit is < 0m or > 10_000m) return "Taxa, tributo ou custo fora do limite.";
        return s.MinMarginPct is < 0m or > 90m ? "Margem mínima entre 0% e 90%." : null;
    }
}
