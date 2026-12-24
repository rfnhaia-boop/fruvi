using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Pricing;

public sealed record RuleChoice(int Id, string Scope, string Strategy, string Label, decimal SurchargePct, decimal? MinContributionPct);
public sealed record CostInfo(decimal? ListPrice, decimal DiscountPct, decimal? PreviousCost, DateOnly? Date, int SupplierId, decimal? PreviousListPrice = null);

/// <summary>Quanto sobra da mesma venda em cada forma de pagamento. Taxa não informada = sobra desconhecida, nunca zero.</summary>
public sealed record PaymentResult(string Key, string Label, decimal? FeePct, decimal? Contribution, decimal? MarginPct);

public sealed record ProductPricing(
    string Id, string Name, string Category, string Unit, string SaleMode, string ImgKey, string? Image, bool Active, string Supplier,
    decimal Price, decimal? Cost, decimal? PreviousCost, DateOnly? CostDate, decimal? ListPrice, decimal DiscountPct,
    RuleChoice Rule, decimal? RulePrice, MinimumPrice Minimum, PriceScenario Current, Health Health,
    MarketSummary Market, Advice Advice, PriceScenario Recommended, IReadOnlyList<string> Flags, string Fingerprint,
    decimal? PreviousListPrice, decimal? ListChangePct, decimal? CostChangePct, decimal? MaxDiscountPct, IReadOnlyList<PaymentResult> Payments);

/// <summary>Junta os dados do banco e roda o motor. Não grava nada.</summary>
public sealed class PricingContext
{
    public required CommercialPolicy Policy { get; init; }
    public required List<Product> Products { get; init; }
    public required List<PricingRule> Rules { get; init; }
    public required List<Campaign> Campaigns { get; init; }
    public required List<MarketReference> References { get; init; }
    public required Dictionary<string, CostInfo> Costs { get; init; }
    public required Dictionary<string, decimal> Sold30 { get; init; }
    public required bool HasSalesHistory { get; init; }
    public required decimal? AverageOrderGoods { get; init; }
    public required PricingCosts Variable { get; init; }
    public required DateOnly Today { get; init; }

    public static async Task<PricingContext> LoadAsync(FruviDbContext db, CancellationToken ct)
    {
        var today = PriceListService.Today;
        var policy = await PriceListService.PolicyAsync(db, ct);
        var since = DateTime.UtcNow.AddDays(-30);
        var valid = db.Orders.AsNoTracking()
            .Where(o => o.CreatedAtUtc >= since && o.Stage != OrderStage.Recusado && o.PaymentStatus != "expired" && o.PaymentStatus != "refunded" && o.PaymentStatus != "pending");
        var orders = await valid.Select(o => new { o.Total, o.DeliveryFee }).ToListAsync(ct);
        // o banco soma por produto e porção: não precisa trazer cada item de cada pedido
        var portions = await valid.SelectMany(o => o.LineItems).GroupBy(l => new { l.ProductId, l.Label })
            .Select(g => new { g.Key.ProductId, g.Key.Label, Quantity = g.Sum(l => l.Quantity) }).ToListAsync(ct);
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var byId = products.ToDictionary(p => p.Id);
        var sold = new Dictionary<string, decimal>();
        foreach (var line in portions)
        {
            if (!byId.TryGetValue(line.ProductId, out var p)) continue;
            sold[p.Id] = sold.GetValueOrDefault(p.Id) + line.Quantity * CostUnits.PerPortion(p.SaleMode, p.Unit, line.Label).Units;
        }
        decimal? average = orders.Count > 0 ? orders.Average(o => Math.Max(0m, o.Total - o.DeliveryFee)) : null;
        var delivery = orders.Count > 0 ? orders.Average(o => o.DeliveryFee) : 0m;

        var history = await db.ProductCostHistory.AsNoTracking().OrderByDescending(h => h.Id)
            .Select(h => new { h.Id, h.ProductId, h.SupplierId, h.PriceListId, h.ListPrice, h.DiscountPct, h.Cost, h.Date }).ToListAsync(ct);
        var costs = history.GroupBy(h => h.ProductId).ToDictionary(g => g.Key, g =>
        {
            var latest = g.First();
            var current = byId.GetValueOrDefault(g.Key)?.Cost ?? latest.Cost;
            // a tabela só vale como base se o custo atual ainda é o que ela gerou
            var table = g.FirstOrDefault(h => h.ListPrice is > 0m);
            if (table is not null && Math.Abs(table.Cost - current) > 0.0001m) table = null;
            var previous = g.Where(h => Math.Abs(h.Cost - current) > 0.0001m).Select(h => (decimal?)h.Cost).FirstOrDefault();
            var older = table is null ? null : g.FirstOrDefault(h => h.Id < table.Id && h.ListPrice is > 0m && h.PriceListId != table.PriceListId);
            return new CostInfo(table?.ListPrice, table?.DiscountPct ?? 0m, previous, latest.Date, (table ?? latest).SupplierId, older?.ListPrice);
        });

        return new PricingContext
        {
            Policy = policy,
            Products = products,
            Rules = await db.PricingRules.AsNoTracking().Where(r => r.Active).ToListAsync(ct),
            Campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct),
            References = await db.MarketReferences.AsNoTracking().Where(r => r.Active).ToListAsync(ct),
            Costs = costs,
            Sold30 = sold,
            HasSalesHistory = orders.Count >= 10,
            AverageOrderGoods = average,
            Variable = PricingCosts.From(policy, average, delivery),
            Today = today
        };
    }

    public static bool InCampaign(Campaign c, string productId) =>
        c.ProductIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(productId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Precedência: campanha, apresentação, produto, fornecedor, categoria, política geral.</summary>
    public RuleChoice RuleFor(Product p)
    {
        var supplier = Costs.GetValueOrDefault(p.Id)?.SupplierId.ToString() ?? "";
        var campaigns = Campaigns.Where(c => InCampaign(c, p.Id)).Select(c => c.Id).ToHashSet();
        var valid = Rules.Where(r => (r.ValidFrom is null || r.ValidFrom <= Today) && (r.ValidTo is null || r.ValidTo >= Today))
            .OrderByDescending(r => r.ValidFrom.HasValue || r.ValidTo.HasValue).ThenByDescending(r => r.Id).ToList();
        (string Scope, Func<PricingRule, bool> Match)[] order =
        [
            ("campaign", r => campaigns.Contains(r.ScopeKey)),
            ("presentation", r => string.Equals(r.ScopeKey, p.Id + "|" + p.Unit, StringComparison.OrdinalIgnoreCase)),
            ("product", r => r.ScopeKey == p.Id),
            ("supplier", r => r.ScopeKey == supplier),
            ("category", r => string.Equals(r.ScopeKey, p.Category, StringComparison.OrdinalIgnoreCase))
        ];
        foreach (var (scope, match) in order)
        {
            if (valid.FirstOrDefault(r => r.Scope == scope && match(r)) is not { } rule) continue;
            var name = PricingGuard.Strategies.FirstOrDefault(s => s.Key == rule.Strategy).Label ?? "Personalizada";
            return new RuleChoice(rule.Id, scope, rule.Strategy, $"{name} ({ScopeName(scope)})", rule.SurchargePct,
                rule.MinContributionMarginPct ?? Policy.MinContributionMarginPct);
        }
        return new RuleChoice(0, "policy", "standard", "Política geral", Policy.SurchargeOnListPct, Policy.MinContributionMarginPct);
    }

    private static string ScopeName(string scope) => scope switch
    { "campaign" => "campanha", "presentation" => "apresentação", "product" => "produto", "supplier" => "fornecedor", _ => "categoria" };

    public MinimumPrice MinimumFor(Product p, RuleChoice rule) =>
        PricingGuard.Minimum(p.Cost > 0 ? p.Cost : null, Variable, Policy.FloorMarkupPct, rule.MinContributionPct);

    private IReadOnlyList<PaymentResult> PaymentsOf(decimal price, decimal? cost) =>
    [.. new (string Key, string Label, decimal? Fee)[]
        {
            ("pix", "Pix", Policy.PixFeePct ?? Policy.PaymentFeePct), ("card", "Cartão", Policy.CardFeePct ?? Policy.PaymentFeePct), ("none", "Na entrega", Policy.CashFeePct)
        }.Select(m =>
        {
            var s = PricingGuard.Scenario(price, cost, Variable with { FeePct = m.Fee });
            return new PaymentResult(m.Key, m.Label, m.Fee, s.Contribution, s.ContributionMarginPct);
        })];

    private static decimal? ChangePct(decimal? before, decimal? after) =>
        before is > 0m && after is { } now ? PricingGuard.Cents((now / before.Value - 1m) * 100m) : null;

    public ProductPricing Analyze(Product p)
    {
        var info = Costs.GetValueOrDefault(p.Id);
        decimal? cost = p.Cost > 0 ? p.Cost : null;
        var rule = RuleFor(p);
        var minimum = MinimumFor(p, rule);
        var rounding = Policy.PriceRounding ?? "exact";
        decimal? rulePrice = info?.ListPrice is { } list ? PricingGuard.Cents(PricingGuard.FromList(list, rule.SurchargePct)) : null;
        var current = PricingGuard.Scenario(p.Price, cost, Variable);
        var exact = PricingGuard.SaleMarginPct(p.Price, cost, Variable);
        var market = MarketPriceComparison.Compare(p, References, Today, Policy.MarketValidityDays);
        var inCampaign = Campaigns.Any(c => c.DiscountPct > 0 && InCampaign(c, p.Id));
        var advice = PricingAdvisor.Recommend(new AdviceInput
        {
            Price = p.Price, Cost = cost, PreviousCost = info?.PreviousCost, RulePrice = rulePrice, Minimum = minimum, Market = market,
            Costs = Variable, Rounding = rounding, MinContributionPct = rule.MinContributionPct, StockTracked = p.TrackStock && !p.OnDemand, Stock = p.Stock,
            SoldLast30Days = Sold30.GetValueOrDefault(p.Id), HasSalesHistory = HasSalesHistory, InCampaign = inCampaign
        });
        var health = PricingGuard.Rate(exact is { } m ? PricingGuard.Cents(m) : null, PricingGuard.Bands(Policy.HealthBands), rule.MinContributionPct);

        var flags = new List<string>();
        if (cost is null) flags.Add("no_cost");
        if (info?.PreviousCost is { } prev && cost is { } c1) flags.Add(c1 > prev ? "cost_up" : "cost_down");
        if (exact < 0 || cost is { } c2 && p.Price < c2) flags.Add("loss");
        if (exact is { } e && rule.MinContributionPct is { } min && e < min || minimum.Price is { } mp && p.Price < mp) flags.Add("low_margin");
        if (market.Position == "above") flags.Add("above_market");
        if (market.Position == "below") flags.Add("below_market");
        if (market.Count == 0) flags.Add("no_reference");

        var pct = Campaigns.Where(c => InCampaign(c, p.Id)).Select(c => c.DiscountPct).DefaultIfEmpty(0).Max();
        var raw = FormattableString.Invariant(
            $"{p.Price:0.00}|{p.Cost:0.0000}|{p.BoxCost ?? 0:0.00}|{p.Active}|{Policy.Version}|{rule.Scope}|{rule.Id}|{rule.SurchargePct:0.00}|{rule.MinContributionPct ?? -1:0.00}|{pct:0.00}|{market.Median ?? 0:0.00}|{market.Count}");
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];

        return new ProductPricing(p.Id, p.Name, p.Category, p.Unit, p.SaleMode, p.ImgKey, p.CustomImageUrl, p.Active, p.Supplier,
            p.Price, cost, info?.PreviousCost, info?.Date, info?.ListPrice, info?.DiscountPct ?? 0m, rule, rulePrice, minimum, current, health,
            market, advice, PricingGuard.Scenario(advice.ProposedPrice, cost, Variable), flags, fingerprint,
            info?.PreviousListPrice, ChangePct(info?.PreviousListPrice, info?.ListPrice), ChangePct(info?.PreviousCost, cost),
            minimum.Price is { } low && p.Price > 0m ? Math.Max(0m, Math.Floor((p.Price - low) * 10000m / p.Price) / 100m) : null, PaymentsOf(p.Price, cost));
    }
}

public static class Recommendations
{
    public static readonly string[] Open = ["pending", "postponed", "review"];

    /// <summary>Cria sugestões de preço para o que mudou e derruba as que perderam a base. Não muda preço nenhum.</summary>
    public static async Task<(int Created, int Invalidated)> RefreshAsync(FruviDbContext db, CancellationToken ct) =>
        await Fruvi.Api.Orders.OrderTransaction.RunAsync(db, "pricing-refresh", async () =>
        {
            var context = await PricingContext.LoadAsync(db, ct);
            var all = await db.PriceRecommendations.Where(r => r.Status != "applied" && r.Status != "reverted" && r.Status != "invalidated").ToListAsync(ct);
            int created = 0, invalidated = 0;
            foreach (var product in context.Products.Where(p => p.Active))
            {
                var row = context.Analyze(product);
                var mine = all.Where(r => r.ProductId == product.Id).ToList();
                var changes = row.Advice.Action is "raise" or "lower" && row.Advice.ProposedPrice != row.Price;
                foreach (var old in mine.Where(r => Open.Contains(r.Status)))
                    if (!changes || old.Fingerprint != row.Fingerprint || old.ExpiresAtUtc < DateTime.UtcNow)
                    {
                        old.Status = "invalidated";
                        old.DecisionNote = "Os dados usados mudaram ou a validade passou.";
                        invalidated++;
                    }
                // já existe (ou já foi recusada/mantida) com a mesma base: não insiste
                if (!changes || mine.Any(r => r.Status != "invalidated" && r.Fingerprint == row.Fingerprint && r.ExpiresAtUtc >= DateTime.UtcNow)) continue;
                db.PriceRecommendations.Add(new PriceRecommendation
                {
                    ProductId = product.Id, ProductName = product.Name, Action = row.Advice.Action, CurrentPrice = row.Price,
                    ProposedPrice = row.Advice.ProposedPrice, MinimumPrice = row.Minimum.Price,
                    MarginBeforePct = row.Current.ContributionMarginPct, MarginAfterPct = row.Recommended.ContributionMarginPct,
                    Reason = row.Advice.Reason, Confidence = row.Advice.Confidence, Fingerprint = row.Fingerprint,
                    PolicyVersion = context.Policy.Version, Rule = row.Rule.Label, ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
                    DetailJson = JsonSerializer.Serialize(new
                    {
                        cost = row.Cost, listPrice = row.ListPrice, discountPct = row.DiscountPct, rulePrice = row.RulePrice,
                        market = new { row.Market.Count, row.Market.Min, row.Market.Median, row.Market.Max },
                        // de onde veio a mediana: permite sair da sugestão e chegar à fonte
                        references = row.Market.Items.Where(i => i.Comparable).Select(i => i.Id),
                        costs = context.Variable, criteria = row.Advice.Criteria, missing = row.Advice.Missing
                    }, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                });
                created++;
            }
            await db.SaveChangesAsync(ct);
            return (created, invalidated);
        }, ct);

    public sealed record Decision(string Action, decimal? Price = null, string? Note = null, bool AcceptUnknownMargin = false, bool AcceptBelowMinimum = false);
    public sealed record Outcome(bool Ok, string Code, string Message, decimal? Price = null);

    /// <summary>
    /// Decide uma sugestão. Na mesma fila das vendas e das edições de produto: recalcula no servidor antes
    /// de aplicar, não aplica duas vezes e desfaz só se o preço ainda é o que ela colocou.
    /// </summary>
    public static Task<Outcome> DecideAsync(FruviDbContext db, int id, Decision d, bool canException, CancellationToken ct) =>
        Fruvi.Api.Orders.OrderTransaction.RunAsync(db, Fruvi.Api.Orders.OrderTransaction.Create, async () =>
        {
            var rec = await db.PriceRecommendations.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rec is null) return new Outcome(false, "not_found", "Sugestão não encontrada.");
            await db.Entry(rec).ReloadAsync(ct);
            var note = Redact.Text(d.Note?.Trim());
            if (note.Length > 200) note = note[..200];

            if (d.Action == "approve" && rec.Status == "applied" && (d.Price is null || d.Price == rec.AppliedPrice))
                return new Outcome(true, "already_applied", "Já tinha sido aplicada.", rec.AppliedPrice);
            if (d.Action == "revert" && rec.Status == "reverted")
                return new Outcome(true, "already_reverted", "Já tinha sido desfeita.", rec.PreviousPrice);
            if (d.Action == "revert" ? rec.Status != "applied" : !Open.Contains(rec.Status))
                return new Outcome(false, "wrong_status", "Essa sugestão já foi decidida ou perdeu a validade.");

            void Stamp(string status)
            {
                rec.Status = status;
                rec.DecidedBy = db.Actor;
                rec.DecidedAtUtc = DateTime.UtcNow;
                rec.DecisionNote = note;
            }

            var status = d.Action switch { "reject" => "rejected", "keep" => "kept", "postpone" => "postponed", "review" => "review", _ => null };
            if (status is not null)
            {
                Stamp(status);
                await db.SaveChangesAsync(ct);
                return new Outcome(true, status, "Registrado.");
            }
            if (d.Action is not ("approve" or "revert")) return new Outcome(false, "bad_action", "Ação desconhecida.");

            var product = await db.Products.FirstOrDefaultAsync(p => p.Id == rec.ProductId, ct);
            if (product is null) return new Outcome(false, "not_found", "O produto não existe mais.");
            await db.Entry(product).ReloadAsync(ct);

            decimal price;
            if (d.Action == "revert")
            {
                if (product.Price != rec.AppliedPrice) return new Outcome(false, "changed", "O preço já mudou de novo depois dessa aprovação; desfazer apagaria a mudança mais nova.");
                price = Math.Max(rec.PreviousPrice!.Value, Product.LowestPrice(product.Cost)); // o preço antigo volta até onde a trava de 20% deixa
            }
            else
            {
                var context = await PricingContext.LoadAsync(db, ct);
                var row = context.Analyze(context.Products.First(p => p.Id == product.Id));
                if (row.Fingerprint != rec.Fingerprint || rec.ExpiresAtUtc < DateTime.UtcNow)
                {
                    Stamp("invalidated");
                    rec.DecisionNote = "Custo, política, campanha ou mercado mudou depois do cálculo.";
                    await db.SaveChangesAsync(ct);
                    return new Outcome(false, "stale", "Os dados mudaram desde o cálculo. Atualize as sugestões.");
                }
                price = Math.Round(d.Price ?? rec.ProposedPrice, 2, MidpointRounding.AwayFromZero);
                if (price <= 0m || price > 100_000m) return new Outcome(false, "bad_price", "Preço inválido.");
                // a trava de 20% não aceita exceção, nem com autorização
                if (Product.LowestPrice(product.Cost) is var lowest && price < lowest)
                    return new Outcome(false, "below_lock", $"Com esse preço ficam menos de {Product.MinSaleMarginPct:0}% com a Fruvi. O menor é R$ {lowest:0.00}.", lowest);
                if (row.Minimum.Price is { } minimum && price < minimum && !(d.AcceptBelowMinimum && canException))
                    return new Outcome(false, "below_minimum", $"Fica abaixo do mínimo protegido (R$ {minimum:0.00}). Só com autorização de exceção.", minimum);
                if ((!row.Minimum.Feasible || context.Variable.Missing.Count > 0 || row.Cost is null) && !d.AcceptUnknownMargin)
                    return new Outcome(false, "unknown_margin", "A margem deste preço é desconhecida (faltam custos ou taxas). Confirme que quer aplicar assim mesmo.");
                rec.MarginAfterPct = PricingGuard.Scenario(price, row.Cost, context.Variable).ContributionMarginPct;
            }

            var previous = product.Price;
            product.MarkupPct = PricingGuard.StoredMarkup(price, product.Cost, product.MarkupPct);
            product.Price = price;
            product.UpdatedAtUtc = DateTime.UtcNow;
            db.PriceOrigin = d.Action == "revert" ? "revert" : "recommendation";
            db.ChangeReason = d.Action == "revert" ? $"Desfeita a sugestão {rec.Id}. {note}".Trim() : $"Sugestão {rec.Id}: {rec.Reason}";
            if (d.Action == "revert") Stamp("reverted");
            else
            {
                rec.PreviousPrice = previous;
                rec.AppliedPrice = price;
                Stamp("applied");
            }
            try { await db.SaveChangesAsync(ct); }
            finally { db.PriceOrigin = "manual"; }
            return new Outcome(true, rec.Status, d.Action == "revert" ? "Preço anterior de volta." : "Preço aplicado.", price);
        }, ct);
}

/// <summary>Quando a política manda travar, a margem mínima vira piso de desconto na loja (campanha, peso, cupom).</summary>
public static class ContributionFloors
{
    public static async Task ApplyAsync(FruviDbContext db, IEnumerable<Product> products, CancellationToken ct)
    {
        var policy = await PriceListService.PolicyAsync(db, ct);
        if (!policy.EnforceContributionFloor || policy.MinContributionMarginPct is null) return;
        var context = await PricingContext.LoadAsync(db, ct);
        foreach (var p in products)
            p.ProtectedFloor = context.MinimumFor(p, context.RuleFor(p)).ContributionFloor;
    }
}
