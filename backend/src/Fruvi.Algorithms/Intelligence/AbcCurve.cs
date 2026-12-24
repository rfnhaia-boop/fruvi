namespace Fruvi.Algorithms.Intelligence;

/// <summary>O que cada produto fez no período. Contribuição nula = não dá para saber (nunca vira zero).</summary>
/// <param name="Capital">Quanto custou comprar o que foi vendido; nulo sem custo.</param>
/// <param name="AgeDays">Há quantos dias o produto existe no cadastro.</param>
public sealed record PortfolioItem(string ProductId, string Name, decimal Revenue, decimal? Contribution, int Orders, string Measure, decimal Quantity, decimal? Capital, int AgeDays);

/// <param name="Class">A, B, C, ou o motivo de ficar fora: negative, unknown, no_sales, new.</param>
public sealed record AbcRow(string ProductId, string Name, decimal? Value, decimal SharePct, decimal CumulativePct, string Class);
public sealed record AbcResult(string Criterion, string Group, decimal Total, IReadOnlyList<AbcRow> Rows, decimal Outside);

public sealed record PortfolioCell(string ProductId, string Name, string Quadrant, int Orders, decimal Contribution);
public sealed record PortfolioMatrix(decimal OrdersCut, decimal ContributionCut, IReadOnlyList<PortfolioCell> Cells, IReadOnlyList<string> Outside);

/// <summary>Curva ABC por critérios separados. Um produto pode ser A em faturamento e C em contribuição. Pura.</summary>
public static class AbcCurve
{
    public static readonly string[] Criteria = ["revenue", "contribution", "orders", "quantity", "capital"];
    public const int NewDays = 14;

    public static (decimal A, decimal B) Cuts(string? csv) => Parse(csv) ?? (80m, 95m);

    public static (decimal A, decimal B)? Parse(string? csv)
    {
        var p = (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return p.Length == 2 && decimal.TryParse(p[0], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var a)
            && decimal.TryParse(p[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var b)
            && a is > 0m and < 100m && b > a && b < 100m ? (a, b) : null;
    }

    /// <summary>
    /// A classe olha o acumulado ANTES do produto: quem começa dentro dos primeiros 80% é A, então o maior é sempre A.
    /// Quilo só disputa com quilo: em "quantity" sai uma curva por medida.
    /// </summary>
    public static IReadOnlyList<AbcResult> Classify(IReadOnlyList<PortfolioItem> items, string criterion, decimal cutA, decimal cutB)
    {
        if (criterion == "quantity")
        {
            var sold = items.Where(i => i.Orders > 0).GroupBy(i => i.Measure).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => One(g.ToList(), criterion, g.Key, i => i.Quantity, cutA, cutB)).ToList();
            var idle = items.Where(i => i.Orders == 0).ToList();
            return idle.Count == 0 ? sold : [.. sold, One(idle, criterion, "sem venda", i => i.Quantity, cutA, cutB)];
        }
        return [One(items, criterion, "", criterion switch
        {
            "revenue" => i => i.Revenue,
            "contribution" => i => i.Contribution,
            "orders" => i => i.Orders,
            "capital" => i => i.Capital,
            _ => throw new ArgumentException("Critério desconhecido.", nameof(criterion))
        }, cutA, cutB)];
    }

    private static AbcResult One(IReadOnlyList<PortfolioItem> items, string criterion, string group, Func<PortfolioItem, decimal?> pick, decimal cutA, decimal cutB)
    {
        string? Out(PortfolioItem i, decimal? v) => i.Orders == 0 ? (i.AgeDays <= NewDays ? "new" : "no_sales") : v is null ? "unknown" : v <= 0m ? "negative" : null;
        var all = items.Select(i => (Item: i, Value: pick(i))).Select(x => (x.Item, x.Value, Why: Out(x.Item, x.Value))).ToList();
        var ranked = all.Where(x => x.Why is null).OrderByDescending(x => x.Value).ThenBy(x => x.Item.ProductId, StringComparer.Ordinal).ToList();
        var total = ranked.Sum(x => x.Value!.Value);
        var rows = new List<AbcRow>();
        var before = 0m;
        foreach (var x in ranked)
        {
            var share = x.Value!.Value * 100m / total;
            rows.Add(new(x.Item.ProductId, x.Item.Name, x.Value, Math.Round(share, 2), Math.Round(before + share, 2), before < cutA ? "A" : before < cutB ? "B" : "C"));
            before += share;
        }
        var outside = all.Where(x => x.Why is not null).OrderBy(x => x.Why, StringComparer.Ordinal).ThenBy(x => x.Value ?? 0m).ThenBy(x => x.Item.Name, StringComparer.Ordinal).ToList();
        rows.AddRange(outside.Select(x => new AbcRow(x.Item.ProductId, x.Item.Name, x.Item.Orders == 0 ? null : x.Value, 0m, 0m, x.Why!)));
        return new(criterion, group, total, rows, outside.Where(x => x.Why == "negative").Sum(x => x.Value ?? 0m));
    }

    /// <summary>
    /// Volume (em quantos pedidos aparece) × contribuição em reais. O corte é a mediana dos próprios produtos,
    /// então "alto" quer dizer alto para a Fruvi, não para o mercado.
    /// </summary>
    public static PortfolioMatrix Matrix(IReadOnlyList<PortfolioItem> items)
    {
        var known = items.Where(i => i.Orders > 0 && i.Contribution is not null).ToList();
        var outside = items.Where(i => i.Orders > 0 && i.Contribution is null).Select(i => i.Name).Order(StringComparer.Ordinal).ToList();
        if (known.Count == 0) return new(0m, 0m, [], outside);
        var orders = Median(known.Select(i => (decimal)i.Orders));
        var money = Median(known.Select(i => i.Contribution!.Value));
        return new(orders, money, known.Select(i => new PortfolioCell(i.ProductId, i.Name,
            (i.Orders >= orders ? "high" : "low") + "_" + (i.Contribution > 0m && i.Contribution >= money ? "high" : "low"), i.Orders, i.Contribution!.Value))
            .OrderByDescending(c => c.Contribution).ToList(), outside);
    }

    private static decimal Median(IEnumerable<decimal> values) => Pricing.ResearchQuality.Median(values);
}
