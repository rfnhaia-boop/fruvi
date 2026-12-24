using Fruvi.Algorithms.Pricing;

namespace Fruvi.Algorithms.Intelligence;

/// <summary>O que mudar no cenário. Campo vazio = fica como está hoje.</summary>
public sealed record StrategyScenario
{
    public string Name { get; init; } = "Cenário";
    /// <summary>current (preço de hoje), surcharge (acréscimo igual), rules (regra de cada produto), market (preço do mercado com mínimo).</summary>
    public string Mode { get; init; } = "current";
    public decimal? SurchargePct { get; init; }
    /// <summary>Acréscimo por produto; vale mais que os outros.</summary>
    public IReadOnlyDictionary<string, decimal>? SurchargeByProduct { get; init; }
    public decimal? SupplierDiscountPct { get; init; }
    /// <summary>Mudança na tabela do fornecedor, em %. Ex.: 10 = tabela 10% mais cara.</summary>
    public decimal? ListChangePct { get; init; }
    /// <summary>Quanto ficar em relação à mediana, no modo market. −3 = 3% abaixo.</summary>
    public decimal? MarketOffsetPct { get; init; }
    public decimal? PriceChangePct { get; init; }
    public decimal? DiscountPct { get; init; }
    public decimal? FeePct { get; init; }
    public decimal? TaxPct { get; init; }
    public decimal? OtherPerUnit { get; init; }
    public decimal? MinMarginPct { get; init; }
    public string? Rounding { get; init; }
    /// <summary>Não deixa o preço furar o mínimo protegido. Preço de hoje que já está abaixo fica como está (e marcado). O desconto promocional respeita o mesmo limite.</summary>
    public bool Protect { get; init; } = true;
}

public sealed record StrategyProduct(string Id, string Name, decimal Price, decimal? Cost, decimal? ListPrice, decimal DiscountPct,
    decimal RuleSurchargePct, decimal? RuleMinMarginPct, decimal? MarketMedian, decimal Sold);

/// <param name="Note">Por que o produto ficou igual ou subiu até o mínimo.</param>
public sealed record StrategyRow(string Id, string Name, decimal Before, decimal After, decimal? CostBefore, decimal? CostAfter, decimal? Minimum,
    decimal? MarginBefore, decimal? MarginAfter, decimal? UnitBefore, decimal? UnitAfter, decimal? TotalBefore, decimal? TotalAfter, decimal Sold,
    bool BelowMinimum, decimal? VsMarketPct, string Note);

/// <param name="AverageMarginPct">Contribuição total ÷ venda total, só dos produtos com conta completa nos dois lados.</param>
public sealed record StrategyTotals(decimal AveragePrice, decimal? AverageMarginPct, decimal? Contribution, decimal Revenue, int BelowMinimum, int Competitive, int WithMarket);

public sealed record StrategyResult(string Name, StrategyTotals Before, StrategyTotals After, decimal? Impact, int Up, int Down, int Same, int Counted, int Total,
    decimal CoveragePct, IReadOnlyList<StrategyRow> Rows, IReadOnlyList<string> Missing);

/// <summary>
/// Refaz o preço do catálogo inteiro com outra estratégia e compara com hoje. A quantidade vendida fica igual nos dois
/// lados: mede a estratégia, não adivinha o cliente. Usa a mesma conta de preço da loja. Pura.
/// </summary>
public static class StrategySimulator
{
    public static readonly string[] Modes = ["current", "surcharge", "rules", "market"];

    public static StrategyResult Run(IReadOnlyList<StrategyProduct> products, StrategyScenario s, PricingCosts costs, decimal floorMarkupPct, string rounding, decimal[] marketBands)
    {
        var next = costs with { FeePct = s.FeePct ?? costs.FeePct, TaxPct = s.TaxPct ?? costs.TaxPct, OtherPerUnit = s.OtherPerUnit ?? costs.OtherPerUnit };
        var rows = products.Select(p => One(p, s, costs, next, floorMarkupPct, s.Rounding ?? rounding)).ToList();
        // só soma quem dá para comparar nos dois lados; o resto aparece como cobertura
        var counted = rows.Where(r => r.TotalBefore is not null && r.TotalAfter is not null && r.Sold > 0m).ToList();
        StrategyTotals Totals(Func<StrategyRow, decimal> price, Func<StrategyRow, decimal?> total, Func<StrategyRow, bool> below, Func<StrategyRow, decimal?> market)
        {
            var revenue = counted.Sum(r => price(r) * r.Sold);
            var contribution = counted.Count > 0 ? counted.Sum(r => total(r)!.Value) : (decimal?)null;
            var known = rows.Select(market).Where(v => v is not null).ToList();
            return new(rows.Count > 0 ? PricingGuard.Cents(rows.Average(price)) : 0m, contribution is { } c && revenue > 0m ? PricingGuard.Cents(c * 100m / revenue) : null,
                contribution, PricingGuard.Cents(revenue), rows.Count(below), known.Count(v => v >= marketBands[0] && v <= marketBands[2]), known.Count);
        }
        var medians = products.ToDictionary(p => p.Id, p => p.MarketMedian);
        decimal? Versus(string id, decimal price) => medians[id] is > 0m ? PricingGuard.Cents((price / medians[id]!.Value - 1m) * 100m) : null;
        var minimumNow = products.ToDictionary(p => p.Id, p => PricingGuard.Minimum(p.Cost, costs, floorMarkupPct, p.RuleMinMarginPct).Price);
        var before = Totals(r => r.Before, r => r.TotalBefore, r => minimumNow[r.Id] is { } m && r.Before < m, r => Versus(r.Id, r.Before));
        var after = Totals(r => r.After, r => r.TotalAfter, r => r.BelowMinimum, r => r.VsMarketPct);
        var sold = rows.Count(r => r.Sold > 0m);
        return new(s.Name, before, after, before.Contribution is { } a && after.Contribution is { } b ? b - a : null,
            rows.Count(r => r.After > r.Before), rows.Count(r => r.After < r.Before), rows.Count(r => r.After == r.Before), counted.Count, rows.Count,
            sold == 0 ? 0m : PricingGuard.Cents(counted.Count * 100m / sold), rows, next.Missing);
    }

    private static StrategyRow One(StrategyProduct p, StrategyScenario s, PricingCosts now, PricingCosts next, decimal floor, string rounding)
    {
        var note = "";
        var list = p.ListPrice is { } l ? l * (1m + (s.ListChangePct ?? 0m) / 100m) : (decimal?)null;
        var cost = p.Cost;
        if (s.SupplierDiscountPct is not null || s.ListChangePct is not null)
        {
            if (list is { } full) cost = Math.Round(full * (1m - (s.SupplierDiscountPct ?? p.DiscountPct) / 100m), 4, MidpointRounding.AwayFromZero);
            else if (p.Cost is { } c && s.SupplierDiscountPct is null) cost = Math.Round(c * (1m + s.ListChangePct!.Value / 100m), 4, MidpointRounding.AwayFromZero);
            else note = "Sem preço de tabela: o custo ficou o de hoje.";
        }

        decimal? own = s.SurchargeByProduct is { } map && map.TryGetValue(p.Id, out var pct) ? pct : null;
        decimal? wanted = own is not null ? list * (1m + own / 100m) : s.Mode switch
        {
            "surcharge" => list * (1m + (s.SurchargePct ?? p.RuleSurchargePct) / 100m),
            "rules" => list * (1m + p.RuleSurchargePct / 100m),
            "market" => p.MarketMedian * (1m + (s.MarketOffsetPct ?? 0m) / 100m),
            _ => p.Price
        };
        if (wanted is null) note = s.Mode == "market" && own is null ? "Sem mercado para comparar: ficou o preço de hoje." : "Sem preço de tabela: ficou o preço de hoje.";
        var keep = wanted is null || own is null && s.Mode == "current";
        var price = (wanted ?? p.Price) * (1m + (s.PriceChangePct ?? 0m) / 100m);
        var minimum = PricingGuard.Minimum(cost, next, floor, s.MinMarginPct ?? p.RuleMinMarginPct).Price;

        // preço de hoje sem mudança nenhuma não é arredondado: a comparação tem de sair zero
        var untouched = (s.PriceChangePct ?? 0m) == 0m && (wanted is null || keep && s.Rounding is null);
        var full1 = untouched ? price : PricingGuard.Round(price, rounding);
        // quem fica com o preço de hoje não é empurrado para cima: a proteção impede de cair, e o aviso de mínimo continua lá
        var limit = keep && minimum is { } m0 ? Math.Min(m0, p.Price) : minimum;
        if (s.Protect && limit is { } low && full1 < low) { full1 = keep ? low : PricingGuard.RoundProtected(low, rounding, low); note = keep ? "Parou no preço mínimo." : "Subiu até o preço mínimo."; }
        if (s.DiscountPct is > 0m)
        {
            var promo = PricingGuard.Cents(full1 * (1m - s.DiscountPct.Value / 100m));
            if (s.Protect && limit is { } low2 && promo < low2) { promo = Math.Min(full1, low2); note = "O desconto parou no preço mínimo."; }
            full1 = promo;
        }

        var (a, b) = (PricingGuard.Scenario(p.Price, p.Cost, now), PricingGuard.Scenario(full1, cost, next));
        return new(p.Id, p.Name, p.Price, full1, p.Cost, cost, minimum, a.ContributionMarginPct, b.ContributionMarginPct, a.Contribution, b.Contribution,
            a.Contribution is { } x ? PricingGuard.Cents(x * p.Sold) : null, b.Contribution is { } y ? PricingGuard.Cents(y * p.Sold) : null, p.Sold,
            minimum is { } m && full1 < m, p.MarketMedian is > 0m ? PricingGuard.Cents((full1 / p.MarketMedian.Value - 1m) * 100m) : null, note);
    }
}
