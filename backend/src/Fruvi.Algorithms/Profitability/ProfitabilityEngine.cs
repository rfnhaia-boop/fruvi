namespace Fruvi.Algorithms.Profitability;

/// <summary>Grau de certeza de um valor. Desconhecido nunca vira zero calado.</summary>
public static class Certainty
{
    public const string Confirmed = "confirmed", Estimated = "estimated", Partial = "partial", Pending = "pending";
}

public sealed record Amount(decimal? Value, string Status)
{
    public static readonly Amount Unknown = new(null, Certainty.Pending);
    public static Amount Sure(decimal value) => new(value, Certainty.Confirmed);
    public static Amount Guess(decimal value) => new(value, Certainty.Estimated);
}

public sealed record EconomicLine(int LineId, string ProductId, string Name, decimal Revenue, decimal Discount, decimal? UnitCost, bool CostConfirmed, decimal CostQuantity);

public sealed record OrderEconomics
{
    public IReadOnlyList<EconomicLine> Lines { get; init; } = [];
    public decimal DeliveryFee { get; init; }
    public decimal Total { get; init; }
    /// <summary>Taxa de pagamento confirmada pelo provedor (substitui a estimativa, nunca soma).</summary>
    public decimal? ConfirmedFee { get; init; }
    public decimal? FeePct { get; init; }
    public int Installments { get; init; } = 1;
    public decimal? InstallmentFeePct { get; init; }
    public decimal? TaxPct { get; init; }
    public decimal? TaxConfirmed { get; init; }
    public decimal? PackagingEstimate { get; init; }
    public decimal? PackagingConfirmed { get; init; }
    public decimal? LogisticsEstimate { get; init; }
    public decimal? LogisticsConfirmed { get; init; }
    public decimal? OtherCostPerUnit { get; init; }
    public decimal? OtherConfirmed { get; init; }
    public decimal Returns { get; init; }
    public decimal FeeRecovered { get; init; }
    public decimal GoodsRecovered { get; init; }
}

public sealed record LineResult(int LineId, string ProductId, string Name, decimal Revenue, decimal? Cost, decimal? Contribution, string Status);

public sealed record OrderResult(
    Amount GrossRevenue, Amount Discounts, Amount Returns, Amount Taxes, Amount NetRevenue,
    Amount Cogs, Amount GrossResult, Amount PaymentFee, Amount Packaging, Amount Logistics, Amount OtherVariable,
    Amount Contribution, IReadOnlyList<string> Missing, IReadOnlyList<LineResult> Lines);

public interface IProfitabilityEngine
{
    OrderResult Evaluate(OrderEconomics order);
}

/// <summary>Conta do resultado de um pedido. Pura: recebe os dados do dia da venda e não consulta nada.</summary>
public sealed class ProfitabilityEngine : IProfitabilityEngine
{
    public static decimal Cents(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public OrderResult Evaluate(OrderEconomics o)
    {
        var missing = new List<string>();
        var discounts = o.Lines.Sum(l => l.Discount);
        var gross = o.Total + discounts;
        var returns = Math.Min(o.Returns, o.Total);

        var taxes = o.TaxConfirmed is { } tc ? Amount.Sure(tc)
            : o.TaxPct is { } tp ? Amount.Guess(Cents((o.Total - returns) * tp / 100m)) // cada parcela fecha em centavos e o resultado é a subtração delas: a coluna da tela sempre soma
            : Unknown("tributos");

        var costKnown = o.Lines.All(l => l.UnitCost is not null);
        Amount cogs;
        if (!costKnown) cogs = Unknown("custo da mercadoria");
        else
        {
            var value = Math.Max(0m, Cents(o.Lines.Sum(l => l.UnitCost!.Value * l.CostQuantity)) - o.GoodsRecovered);
            cogs = o.Lines.All(l => l.CostConfirmed) ? Amount.Sure(value) : Amount.Guess(value);
        }

        Amount fee;
        if (o.ConfirmedFee is { } real) fee = Amount.Sure(Math.Max(0m, real - o.FeeRecovered));
        else if (o.FeePct is { } pct)
        {
            var extra = o.Installments > 1 ? o.InstallmentFeePct : 0m;
            fee = extra is null ? Unknown("taxa do parcelamento")
                : Amount.Guess(Math.Max(0m, Cents(o.Total * (pct + extra.Value * (o.Installments - 1)) / 100m) - o.FeeRecovered));
        }
        else fee = Unknown("taxa do pagamento");

        var packaging = Known(o.PackagingConfirmed, o.PackagingEstimate, "embalagem");
        var logistics = Known(o.LogisticsConfirmed, o.LogisticsEstimate, "logística");
        var other = o.OtherConfirmed is { } oc ? Amount.Sure(oc)
            : o.OtherCostPerUnit is { } per ? Amount.Guess(Cents(per * o.Lines.Sum(l => l.CostQuantity)))
            : Unknown("outros custos variáveis");

        var netValue = o.Total - returns - (taxes.Value ?? 0m);
        var net = new Amount(netValue, taxes.Value is null ? Certainty.Partial : Worst(taxes.Status, Certainty.Confirmed));
        var grossResult = cogs.Value is null ? Amount.Unknown : new Amount(netValue - cogs.Value.Value, Worst(net.Status, cogs.Status));

        Amount[] variable = [fee, packaging, logistics, other];
        Amount contribution;
        if (grossResult.Value is null) contribution = Amount.Unknown;
        else
        {
            var value = grossResult.Value.Value - variable.Sum(a => a.Value ?? 0m);
            var status = variable.Any(a => a.Value is null) ? Certainty.Partial : variable.Aggregate(grossResult.Status, (s, a) => Worst(s, a.Status));
            contribution = new Amount(value, status);
        }

        // o que é do pedido inteiro (frete cobrado, taxa, embalagem...) é rateado pelo faturamento de cada linha
        var revenue = o.Lines.Sum(l => l.Revenue);
        var costs = o.Lines.Sum(l => (l.UnitCost ?? 0m) * l.CostQuantity);
        var shared = o.Total - returns - (taxes.Value ?? 0m) - variable.Sum(a => a.Value ?? 0m) + Math.Min(o.GoodsRecovered, costs);
        var lines = o.Lines.Select(l =>
        {
            var share = revenue > 0 ? l.Revenue / revenue : 1m / o.Lines.Count;
            var cost = l.UnitCost is { } u ? u * l.CostQuantity : (decimal?)null;
            var contrib = cost is null ? (decimal?)null : shared * share - cost.Value;
            return new LineResult(l.LineId, l.ProductId, l.Name, Cents(l.Revenue), cost is null ? null : Cents(cost.Value),
                contrib is null ? null : Cents(contrib.Value),
                cost is null ? Certainty.Pending : contribution.Status == Certainty.Partial ? Certainty.Partial : l.CostConfirmed ? Certainty.Confirmed : Certainty.Estimated);
        }).ToList();
        // os centavos que sobram do arredondamento vão para a maior linha: a soma dos itens é o resultado do pedido
        if (contribution.Value is { } whole && lines.Count > 0 && Cents(whole) - lines.Sum(l => l.Contribution ?? 0m) is not 0m and var rest)
        {
            var biggest = lines.IndexOf(lines.MaxBy(l => l.Revenue)!);
            lines[biggest] = lines[biggest] with { Contribution = lines[biggest].Contribution + rest };
        }

        return new OrderResult(
            Round(Amount.Sure(gross)), Round(Amount.Sure(discounts)), Round(Amount.Sure(returns)), Round(taxes), Round(net),
            Round(cogs), Round(grossResult), Round(fee), Round(packaging), Round(logistics), Round(other),
            Round(contribution), missing, lines);

        Amount Unknown(string what) { missing.Add(what); return Amount.Unknown; }
        Amount Known(decimal? sure, decimal? guess, string what) =>
            sure is { } s ? Amount.Sure(Cents(s)) : guess is { } g ? Amount.Guess(Cents(g)) : Unknown(what);
    }

    private static Amount Round(Amount a) => a.Value is { } v ? a with { Value = Cents(v) } : a;

    /// <summary>O status mais fraco entre dois: pendente &gt; parcial &gt; estimado &gt; confirmado.</summary>
    public static string Worst(string a, string b)
    {
        static int Rank(string s) => s switch { Certainty.Pending => 3, Certainty.Partial => 2, Certainty.Estimated => 1, _ => 0 };
        return Rank(a) >= Rank(b) ? a : b;
    }
}
