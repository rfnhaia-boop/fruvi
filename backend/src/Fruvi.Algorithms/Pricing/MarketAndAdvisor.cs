using System.Globalization;
using System.Text;
using Fruvi.Algorithms.Profitability;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Pricing;

public sealed record MarketItem(
    int Id, string Establishment, string ProductName, string Packaging, decimal Price, decimal? PricePerUnit,
    DateOnly CollectedOn, string Confidence, bool Comparable, string Why, string Grade = "D", string GradeWhy = "", bool Used = false);

public sealed record MarketSummary(
    int Count, decimal? Min, decimal? Max, decimal? Average, decimal? Median, int? NewestAgeDays,
    decimal? DifferenceValue, decimal? DifferencePct, string Position, IReadOnlyList<MarketItem> Items);

/// <summary>Só compara o que é equivalente; o resto aparece à parte, com o motivo.</summary>
public static class MarketPriceComparison
{
    public const int DefaultValidityDays = 15;
    public const decimal MaxRatio = 3m;
    public const string TooFar = "diferença grande demais: confira o peso ou a embalagem";

    private static string Plain(string? text) => new string((text ?? "").Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant().Trim();

    /// <summary>Preço da referência convertido para a unidade em que a Fruvi vende o produto.</summary>
    public static (decimal? Price, string Why) PerProductUnit(Product product, string unit, decimal quantity, decimal price)
    {
        if (quantity <= 0m) return (null, "quantidade inválida");
        var u = Plain(unit);
        var productKg = CostUnits.Kg(product.Unit) ?? (product.SaleMode == "kg" ? 1m : (decimal?)null);
        if (u is "kg" or "g")
        {
            if (productKg is null) return (null, "a Fruvi vende por unidade, a referência é por peso");
            var refKg = u == "kg" ? quantity : quantity / 1000m;
            return (PricingGuard.Cents(price / refKg * productKg.Value), "");
        }
        if (u is "un" or "dz")
        {
            if (productKg is not null) return (null, "a Fruvi vende por peso, a referência é por unidade");
            // "Bandeja 30 ovos": o número vem no meio da apresentação
            var inside = System.Text.RegularExpressions.Regex.Match(Plain(product.Unit), @"\b(\d{1,3})\s*(ovos|unidades)\b");
            var units = inside.Success ? decimal.Parse(inside.Groups[1].Value, CultureInfo.InvariantCulture) : CostUnits.PerPortion(product.SaleMode, "1 un", product.Unit).Units;
            var refUnits = u == "dz" ? quantity * 12m : quantity;
            return (PricingGuard.Cents(price / refUnits * Math.Max(1m, units)), "");
        }
        return (null, "unidade desconhecida");
    }

    public static (bool Comparable, decimal Price, decimal? PerUnit, string Why) Judge(Product product, MarketReference r, DateOnly today, int validityDays)
    {
        // promoção sem condição é o preço de hoje naquela loja, mas não serve de base: fica o normal
        var price = r.NormalPrice;
        var (perUnit, why) = PerProductUnit(product, r.Unit, r.Quantity, price > 0 ? price : r.PromoPrice ?? 0m);
        string? reason = null;
        var name = Plain(product.Name);
        var organic = name.Contains("organic");
        if (price <= 0m) reason = r.PromoCondition.Length > 0 ? "só tem preço promocional com condição" : "só tem preço promocional";
        else if (perUnit is null) reason = why;
        else if (r.Wholesale) reason = "preço de atacado";
        else if ((r.Classification == "organic") != organic) reason = organic ? "a da Fruvi é orgânica" : "é orgânico";
        else if (Equivalence.Of(product, r) is { Grade: "C" or "D" } e) reason = e.Why;
        // 3 vezes mais caro ou mais barato não é concorrência: é outro peso, outro maço ou erro de digitação
        else if (product.Price > 0m && (perUnit > product.Price * MaxRatio || perUnit < product.Price / MaxRatio)) reason = TooFar;
        else if (r.CollectedOn > today) reason = "data de coleta no futuro";
        else if (r.ValidUntil is { } until ? until < today : r.CollectedOn.AddDays(validityDays) < today) reason = "vencida";
        return (reason is null, price > 0 ? price : r.PromoPrice ?? 0m, perUnit, reason ?? "");
    }

    public static MarketSummary Compare(Product product, IEnumerable<MarketReference> references, DateOnly today, int? validityDays)
    {
        var days = validityDays ?? DefaultValidityDays;
        var items = references.Where(r => r.Active && r.ProductId == product.Id)
            .OrderByDescending(r => r.CollectedOn).ThenByDescending(r => r.Id)
            .Select(r =>
            {
                var j = Judge(product, r, today, days);
                var e = Equivalence.Of(product, r);
                // unidade, atacado e orgânico já barram antes do nome
                var grade = j.PerUnit is null || r.Wholesale || j.Why is "a da Fruvi é orgânica" or "é orgânico" or "variedade diferente" ? new EquivalenceResult("D", j.Why)
                    : j.Why == TooFar ? new EquivalenceResult("C", j.Why) : e;
                return new MarketItem(r.Id, r.Establishment, r.ProductName, r.Packaging, j.Price, j.PerUnit, r.CollectedOn, r.Confidence, j.Comparable, j.Why, grade.Grade, grade.Why);
            }).ToList();
        // uma por estabelecimento: a mais recente que dá para comparar
        var used = items.Where(i => i.Comparable).GroupBy(i => Plain(i.Establishment)).Select(g => g.First()).ToList();
        var chosen = used.Select(i => i.Id).ToHashSet();
        items = items.Select(i => chosen.Contains(i.Id) ? i with { Used = true } : i).ToList();
        if (used.Count == 0)
            return new MarketSummary(0, null, null, null, null, null, null, null, items.Count == 0 ? "no_reference" : "no_comparable", items);
        var sorted = used.Select(i => i.PricePerUnit!.Value).Order().ToList();
        var median = PricingGuard.Cents((sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2m);
        var diff = product.Price - median;
        var pct = median > 0 ? PricingGuard.Cents(diff * 100m / median) : 0m;
        return new MarketSummary(used.Count, sorted[0], sorted[^1], PricingGuard.Cents(sorted.Average()), median,
            used.Min(i => today.DayNumber - i.CollectedOn.DayNumber), PricingGuard.Cents(diff), pct,
            pct > 5m ? "above" : pct < -5m ? "below" : "aligned", items);
    }
}

public sealed record AdviceInput
{
    public required decimal Price { get; init; }
    public required decimal? Cost { get; init; }
    public required decimal? PreviousCost { get; init; }
    public required decimal? RulePrice { get; init; }
    public required MinimumPrice Minimum { get; init; }
    public required MarketSummary Market { get; init; }
    public required PricingCosts Costs { get; init; }
    public string Rounding { get; init; } = "exact";
    public decimal? MinContributionPct { get; init; }
    public bool StockTracked { get; init; }
    public int Stock { get; init; }
    public decimal SoldLast30Days { get; init; }
    public bool HasSalesHistory { get; init; }
    public bool InCampaign { get; init; }
}

public sealed record Advice(string Action, decimal ProposedPrice, string Reason, IReadOnlyList<string> Criteria, string Confidence, IReadOnlyList<string> Missing);

/// <summary>Recomendação determinística: sempre com motivo, critérios e o que falta. Não prevê venda.</summary>
public static class PricingAdvisor
{
    private static string Brl(decimal v) => "R$ " + v.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    // Regra do fundador (23/12/2026): 35% sobre a tabela; depois compara. Se ainda ficar muito abaixo do mercado, sobe mais um pouco.
    /// <summary>Até onde a regra sobe quando sobra espaço: 15% abaixo do preço do meio.</summary>
    public const decimal MarketGoal = 0.85m;
    /// <summary>"Mais um pouco": no máximo 10% acima do preço da regra por vez.</summary>
    public const decimal MaxMarketStep = 1.10m;
    /// <summary>Uma loja só não prova que o mercado está mais caro.</summary>
    public const int MinStoresToStep = 2;

    /// <summary>Preço da regra já comparado com o mercado. Só sobe; nunca passa de 15% abaixo da mediana por causa dele.</summary>
    public static decimal? WithMarket(decimal? rulePrice, MarketSummary market) =>
        rulePrice is { } rule && market.Count >= MinStoresToStep && market.Median * MarketGoal is { } goal && goal > rule
            ? PricingGuard.Cents(Math.Min(goal, rule * MaxMarketStep)) : rulePrice;

    public static Advice Recommend(AdviceInput i)
    {
        var criteria = new List<string>();
        var missing = i.Costs.Missing.ToList();
        if (i.Cost is not > 0m)
            return new("hold_no_info", i.Price, "Sem custo cadastrado: aprove uma tabela do fornecedor ou informe o custo.", ["custo desconhecido"], "low", ["custo da mercadoria", .. missing]);

        var floor = i.Minimum.Price;
        var market = i.Market.Median;
        if (i.MinContributionPct is null) missing.Add("margem de contribuição mínima");
        if (market is null) missing.Add("referência de mercado comparável");
        var confidence = i.Costs.Missing.Count > 0 ? "low" : i.Market.Count >= 3 ? "high" : "medium";
        if (i.RulePrice is { } rp) criteria.Add($"regra comercial sugere {Brl(rp)}");
        if (floor is { } f) criteria.Add($"mínimo protegido {Brl(f)}");
        if (market is { } med) criteria.Add($"mediana de {i.Market.Count} concorrente(s) {Brl(med)}");

        if (!i.Minimum.Feasible)
            return new("review_supplier", i.Price, i.Minimum.Note, criteria, "low", missing);

        var compared = WithMarket(i.RulePrice, i.Market);
        var stepped = compared > i.RulePrice;
        if (stepped) criteria.Add($"sobra espaço até o mercado: {Brl(compared!.Value)}");
        var target = PricingGuard.RoundProtected(compared ?? i.Price, i.Rounding, floor);
        // a regra não leva a Fruvi a ficar mais cara que o mercado: a sugestão para no preço do meio
        var capped = market is { } top && target > top && (floor is null || top >= floor);
        var raiseTo = capped ? market!.Value : target;
        var costUp = i.PreviousCost is > 0m && i.Cost > i.PreviousCost;
        Advice Say(string action, decimal price, string reason) => new(action, price, reason, criteria, confidence, missing);

        if (floor is { } protectedFloor && i.Price < protectedFloor)
            return Say("raise", raiseTo, $"Está abaixo do mínimo protegido ({Brl(protectedFloor)}).");
        if (market is { } under0 && under0 < i.Cost.Value)
            return Say("suspend", i.Price, $"O mercado vende a {Brl(under0)}, abaixo do seu custo ({Brl(i.Cost.Value)}): avalie suspender ou trocar de fornecedor.");
        if (market is { } m && floor is { } low && m < low)
            return Say("review_supplier", i.Price, $"O mercado vende a {Brl(m)}, abaixo do seu mínimo ({Brl(low)}): o custo do fornecedor está apertando.");
        if (raiseTo > i.Price && costUp)
            return Say("raise", raiseTo, $"O custo subiu de {Brl(i.PreviousCost!.Value)} para {Brl(i.Cost.Value)}." + (capped ? $" A sugestão para no preço do mercado ({Brl(market!.Value)})." : ""));
        // menos de 1% é troco: não vale mexer no preço
        if (market is { } under && i.RulePrice is { } rule && raiseTo >= i.Price * 1.01m)
            return Say("raise", raiseTo,
                stepped ? $"A regra dá {Brl(rule)}, ainda mais de 15% abaixo do mercado ({Brl(under)}). Dá para subir mais um pouco."
                : capped ? $"A regra pede {Brl(rule)}, mas o mercado vende a {Brl(under)}. A sugestão para no preço do mercado."
                : $"A regra pede {Brl(rule)} e ainda fica dentro do mercado ({Brl(under)}).");
        // sem preço de tabela não há regra para comparar: só acerta o arredondamento de quem está bem abaixo do mercado
        if (market is { } far && i.RulePrice is null && i.Price < far * 0.90m && raiseTo > i.Price)
            return Say("raise", raiseTo, $"Está {Math.Abs(i.Market.DifferencePct!.Value):0.#}% abaixo da mediana e há folga para subir.");
        // concorrente mais barato sozinho não basta: só baixa se a regra também pede e o mercado confirma
        if (market is { } above && i.Price > above * 1.05m && target < i.Price)
            return Say("lower", target, $"Está acima da mediana comparável ({Brl(above)}) e a sua regra permite baixar sem passar do mínimo.");
        if (market is null && i.RulePrice is not null && target >= i.Price * 1.01m)
            return Say("raise", target, "A regra comercial pede um preço mais alto. Sem concorrente para conferir.");
        if (i.StockTracked && i.Stock > 0 && i.HasSalesHistory && i.SoldLast30Days == 0 && !i.InCampaign && floor is { } f2 && i.Price > f2 * 1.10m)
            return Say("promote", i.Price, "Tem estoque e não vendeu nos últimos 30 dias; há folga para uma promoção. Isso não garante venda.");
        if (market is null && i.Market.Items.Count > 0)
            return Say("review_presentation", i.Price, "As referências que existem são de outra apresentação: " + i.Market.Items[0].Why + ".");
        if (i.RulePrice is null && market is null)
            return Say("hold_no_info", i.Price, "Sem preço de tabela nem concorrente: não há base para sugerir mudança.");
        if (capped && target > i.Price)
            return Say("keep", i.Price, $"A regra pede {Brl(target)}, mas o mercado vende a {Brl(market!.Value)}. Subir deixaria a Fruvi mais cara.");
        return Say("keep", i.Price, "Preço dentro da regra e acima do mínimo.");
    }
}
