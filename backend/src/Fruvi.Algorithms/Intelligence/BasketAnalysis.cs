namespace Fruvi.Algorithms.Intelligence;

/// <summary>Um pedido válido, só com o que interessa: quais produtos e quanto cada um deixou. Sem cliente.</summary>
public sealed record Basket(IReadOnlyDictionary<string, decimal?> Items, decimal Total);

/// <param name="SupportPct">Em quantos % dos pedidos os dois aparecem.</param>
/// <param name="ConfidencePct">De quem leva A, quantos % levam B.</param>
/// <param name="Lift">Quantas vezes mais comum que o acaso. 1 = coincidência.</param>
/// <param name="Contribution">Quanto B deixou, em média, nos pedidos em que veio com A. Nulo sem custo.</param>
public sealed record BasketPair(string A, string B, int Orders, decimal SupportPct, decimal ConfidencePct, decimal Lift, decimal ChiSquare, decimal? Contribution, string Evidence);

public sealed record BasketItem(string ProductId, int Orders, decimal AverageTicketWith, decimal? AverageTicketWithout);

/// <param name="Reason">Vazio quando há dados suficientes; senão diz o que falta.</param>
public sealed record BasketResult(int Orders, int MultiItem, bool Enough, string Reason, IReadOnlyList<BasketPair> Pairs, IReadOnlyList<BasketItem> Items);

/// <summary>Produtos que saem juntos. Mostra associação, nunca causa. Pura.</summary>
public static class BasketAnalysis
{
    /// <summary>Qui-quadrado com 1 grau de liberdade: acima disso, a chance de ser coincidência é menor que 1%.</summary>
    public const decimal Significant = 6.635m;
    /// <summary>Como milhares de pares são testados de uma vez, "forte" exige chance de coincidência menor que 0,01%.</summary>
    public const decimal VerySignificant = 15.137m;
    /// <summary>Menos que 10% acima do acaso não ajuda a decidir nada, mesmo com muito pedido.</summary>
    public const decimal MinLift = 1.1m;

    public static BasketResult Analyze(IReadOnlyList<Basket> baskets, int minOrders, int minPair, int top = 40)
    {
        var n = baskets.Count;
        var multi = baskets.Count(b => b.Items.Count > 1);
        var ticket = baskets.Sum(b => b.Total);
        var alone = new Dictionary<string, (int Count, decimal Ticket)>(StringComparer.Ordinal);
        var both = new Dictionary<(string, string), (int Count, decimal A, int KnownA, decimal B, int KnownB)>();
        foreach (var b in baskets)
        {
            var ids = b.Items.Keys.Order(StringComparer.Ordinal).ToArray();
            foreach (var id in ids) alone[id] = alone.TryGetValue(id, out var o) ? (o.Count + 1, o.Ticket + b.Total) : (1, b.Total);
            for (var i = 0; i < ids.Length; i++)
                for (var j = i + 1; j < ids.Length; j++)
                {
                    var (a, c) = (b.Items[ids[i]], b.Items[ids[j]]);
                    var x = both.GetValueOrDefault((ids[i], ids[j]));
                    both[(ids[i], ids[j])] = (x.Count + 1, x.A + (a ?? 0m), x.KnownA + (a is null ? 0 : 1), x.B + (c ?? 0m), x.KnownB + (c is null ? 0 : 1));
                }
        }

        var items = alone.OrderByDescending(x => x.Value.Count).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => new BasketItem(x.Key, x.Value.Count,
            R(x.Value.Ticket / x.Value.Count), n > x.Value.Count ? R((ticket - x.Value.Ticket) / (n - x.Value.Count)) : null)).ToList();
        if (n < minOrders)
            return new(n, multi, false, $"São {n} pedido(s) no período; a conta começa a valer com {minOrders}.", [], items);

        var pairs = new List<BasketPair>();
        foreach (var ((p, q), x) in both)
        {
            if (x.Count < minPair) continue;
            var (cp, cq) = (alone[p].Count, alone[q].Count);
            var lift = (decimal)x.Count * n / ((decimal)cp * cq);
            // tabela 2×2: juntos, só um, só o outro, nenhum
            decimal ad = (decimal)x.Count * (n - cp - cq + x.Count), bc = (decimal)(cp - x.Count) * (cq - x.Count);
            var under = (decimal)cp * cq * (n - cp) * (n - cq);
            var chi = under > 0m ? (ad - bc) * (ad - bc) / under * n : 0m;
            if (lift < MinLift || chi < Significant) continue;
            var evidence = x.Count >= minPair * 4 && lift >= 1.2m && chi >= VerySignificant ? "strong" : "initial";
            // só o sentido em que a frase "quem leva A leva B" é mais verdadeira
            var forward = cp <= cq;
            pairs.Add(new(forward ? p : q, forward ? q : p, x.Count, R(x.Count * 100m / n), R(x.Count * 100m / Math.Min(cp, cq)), R(lift), R(chi),
                forward ? x.KnownB == x.Count ? R(x.B / x.Count) : null : x.KnownA == x.Count ? R(x.A / x.Count) : null, evidence));
        }
        return new(n, multi, true, "", pairs.OrderByDescending(x => x.Evidence == "strong").ThenByDescending(x => x.ChiSquare).ThenBy(x => x.A, StringComparer.Ordinal).ThenBy(x => x.B, StringComparer.Ordinal).Take(top).ToList(), items);
    }

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
