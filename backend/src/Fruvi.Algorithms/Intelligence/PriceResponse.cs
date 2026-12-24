using Fruvi.Algorithms.Pricing;

namespace Fruvi.Algorithms.Intelligence;

/// <param name="RequiredQuantity">Quanto precisa vender para a contribuição total não mudar; nulo quando não existe.</param>
/// <param name="ChangePct">Quanto isso é a mais (+) ou pode ser a menos (−).</param>
public sealed record Breakeven(decimal? RequiredQuantity, decimal? ChangePct, string Text);

/// <summary>Um período da história: preço cobrado e quanto saiu por dia em que o produto estava à venda.</summary>
public sealed record PricePoint(decimal Price, decimal QuantityPerDay, int Days, bool Special);

/// <param name="Status">observed ou insufficient.</param>
public sealed record ElasticityResult(string Status, decimal? Elasticity, decimal? FitPct, int Periods, decimal PriceRangePct, string Confidence, string Text, IReadOnlyList<string> Missing);

/// <summary>
/// Preço × quantidade. "Breakeven" é conta exata; "Observe" mede o passado e só responde quando há dado de verdade.
/// Nenhuma das duas prevê venda.
/// </summary>
public static class PriceResponse
{
    /// <summary>Quantidade necessária = quantidade atual × contribuição atual ÷ contribuição nova.</summary>
    public static Breakeven Equilibrium(decimal quantity, decimal? before, decimal? after)
    {
        if (before is null || after is null) return new(null, null, "Falta custo ou taxa: não dá para calcular.");
        if (before <= 0m) return new(null, null, "Hoje o produto já não deixa contribuição: não há resultado para empatar.");
        if (after <= 0m) return new(null, null, "Com essa mudança cada venda deixa prejuízo ou zero. Vender mais não compensa.");
        var ratio = before.Value / after.Value;
        var change = Math.Round((ratio - 1m) * 100m, 2, MidpointRounding.AwayFromZero);
        return new(Math.Round(quantity * ratio, 2, MidpointRounding.AwayFromZero), change,
            change == 0m ? "A contribuição não muda." : change > 0m ? "Precisa vender mais para empatar." : "Pode vender menos e ainda empatar.");
    }

    /// <summary>Maior desconto, em %, antes de furar o mínimo protegido.</summary>
    public static decimal? MaxDiscountPct(decimal price, decimal? minimum) =>
        minimum is { } low && price > 0m ? Math.Max(0m, Math.Floor((price - low) * 10000m / price) / 100m) : null;

    public const int MinPeriods = 6, MinPriceLevels = 3;
    public const decimal MinPriceRangePct = 8m;

    /// <summary>
    /// Inclinação de ln(quantidade) por ln(preço). Períodos com campanha ou cupom forte ficam de fora,
    /// porque ali a venda não mudou só pelo preço.
    /// </summary>
    public static ElasticityResult Observe(IReadOnlyList<PricePoint> history)
    {
        var points = history.Where(p => !p.Special && p.Price > 0m && p.QuantityPerDay > 0m && p.Days > 0).ToList();
        var levels = points.Select(p => p.Price).Distinct().Count();
        var range = points.Count > 0 ? Math.Round((points.Max(p => p.Price) - points.Min(p => p.Price)) * 100m / points.Min(p => p.Price), 2) : 0m;
        var missing = new List<string>();
        if (points.Count < MinPeriods) missing.Add($"{MinPeriods} períodos com venda fora de campanha (há {points.Count})");
        if (levels < MinPriceLevels) missing.Add($"{MinPriceLevels} preços diferentes (há {levels})");
        if (range < MinPriceRangePct) missing.Add($"variação de preço de pelo menos {MinPriceRangePct:0}% (foi {range:0.#}%)");
        if (missing.Count > 0) return new("insufficient", null, null, points.Count, range, "none", "Ainda não dá para medir como a venda reage ao preço.", missing);

        double w = 0, sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
        foreach (var p in points)
        {
            double x = Math.Log((double)p.Price), y = Math.Log((double)p.QuantityPerDay), k = p.Days;
            w += k; sx += k * x; sy += k * y; sxx += k * x * x; sxy += k * x * y; syy += k * y * y;
        }
        double vx = sxx - sx * sx / w, vy = syy - sy * sy / w, cov = sxy - sx * sy / w;
        if (vx <= 0) return new("insufficient", null, null, points.Count, range, "none", "Ainda não dá para medir como a venda reage ao preço.", ["preços diferentes"]);
        var slope = cov / vx;
        var fit = vy <= 0 ? 0 : cov * cov / (vx * vy);
        var value = Math.Round((decimal)slope, 2);
        var confidence = fit >= 0.6 && points.Count >= 10 ? "medium" : "low";
        if (value >= 0m)
            return new("observed", value, Math.Round((decimal)fit * 100m, 1), points.Count, range, "low",
                "No passado a venda não caiu quando o preço subiu. Provavelmente outra coisa mexeu na venda; não use para decidir preço.", []);
        return new("observed", value, Math.Round((decimal)fit * 100m, 1), points.Count, range, confidence,
            $"No passado, cada 1% a mais no preço veio junto com {Math.Abs(value):0.##}% a menos de venda.", []);
    }
}
