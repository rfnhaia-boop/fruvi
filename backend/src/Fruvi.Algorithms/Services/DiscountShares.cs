namespace Fruvi.Algorithms.Services;

/// <summary>Reparte os descontos da sacola entre os itens, fechando nos centavos.</summary>
public static class DiscountShares
{
    /// <summary>
    /// O desconto automático vale para todos; o cupom, só para os itens em que ele vale.
    /// A soma devolvida é sempre igual ao desconto do pedido, e nenhum item recebe parte negativa.
    /// </summary>
    public static decimal[] Split(IReadOnlyList<decimal> lines, decimal automatic, decimal coupon, Func<int, bool>? eligible = null)
    {
        var all = Spread(lines, automatic, _ => true);
        // cupom que não acha item (regra mudou depois da compra): reparte por igual, para a conta não ficar aberta
        var some = eligible is not null && Enumerable.Range(0, lines.Count).Any(i => eligible(i) && lines[i] > 0m);
        var part = Spread(lines, coupon, some ? eligible! : _ => true);
        return all.Zip(part, (a, b) => a + b).ToArray();
    }

    private static decimal[] Spread(IReadOnlyList<decimal> lines, decimal amount, Func<int, bool> counts)
    {
        var result = new decimal[lines.Count];
        var total = 0m;
        for (var i = 0; i < lines.Count; i++) if (counts(i)) total += lines[i];
        if (total <= 0m)
        {
            if (lines.Count > 0) result[^1] = amount;
            return result;
        }
        decimal seen = 0m, given = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!counts(i)) continue;
            seen += lines[i];
            // arredonda o acumulado, não cada parte: o centavo que sobra cai onde ele nasce
            var upTo = seen == total ? amount : Math.Round(amount * seen / total, 2, MidpointRounding.AwayFromZero);
            result[i] = upTo - given;
            given = upTo;
        }
        return result;
    }
}
