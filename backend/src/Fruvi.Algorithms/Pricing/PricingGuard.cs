using System.Globalization;
using Fruvi.Algorithms.Profitability;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Pricing;

/// <summary>
/// Custos variáveis que entram no preço de UM produto. Nulo = não informado (nunca vira zero).
/// Custos do pedido (embalagem, entrega) entram como fatia da venda, para não serem cobrados em
/// cheio de cada item.
/// </summary>
public sealed record PricingCosts(decimal? FeePct, decimal? TaxPct, decimal? PackagingPct, decimal? LogisticsPct, decimal? OtherPerUnit, string FeeSource)
{
    public IReadOnlyList<string> Missing
    {
        get
        {
            var list = new List<string>();
            if (FeePct is null) list.Add("taxa do pagamento");
            if (TaxPct is null) list.Add("tributos");
            if (PackagingPct is null) list.Add("embalagem");
            if (LogisticsPct is null) list.Add("logística");
            if (OtherPerUnit is null) list.Add("outros custos variáveis");
            return list;
        }
    }

    /// <summary>
    /// Da política comercial. A taxa é a maior entre as formas de pagamento (proteção pelo pior caso):
    /// Pix e cartão precisam estar informados; a de pagar na entrega entra quando existe.
    /// Custo por pedido vira % usando o pedido médio; sem pedido médio, fica desconhecido (a não ser que seja zero).
    /// </summary>
    public static PricingCosts From(CommercialPolicy policy, decimal? averageOrderGoods, decimal averageDeliveryCharged)
    {
        var pix = policy.PixFeePct ?? policy.PaymentFeePct;
        var card = policy.CardFeePct ?? policy.PaymentFeePct;
        decimal? fee = pix is null || card is null ? null : Math.Max(Math.Max(pix.Value, card.Value), policy.CashFeePct ?? 0m);
        var source = fee is null ? "não informada" : fee == card ? "cartão" : fee == pix ? "Pix" : "na entrega";

        decimal? Share(decimal? perOrder, decimal covered)
        {
            if (perOrder is not { } value) return null;
            var net = Math.Max(0m, value - covered);
            if (net == 0m) return 0m;
            return averageOrderGoods is > 0m ? net * 100m / averageOrderGoods.Value : null;
        }

        return new PricingCosts(fee, policy.TaxPct, Share(policy.PackagingPerOrder, 0m),
            Share(policy.LogisticsPerOrder, averageDeliveryCharged), policy.OtherCostPerUnit, source);
    }
}

/// <summary>Como o preço se divide, com cada cobrança arredondada em centavos como na venda.</summary>
public sealed record PriceScenario(
    decimal Price, decimal? UnitCost, decimal? Fee, decimal? Tax, decimal? Packaging, decimal? Logistics, decimal? Other,
    decimal? Contribution, decimal? ContributionMarginPct, decimal? GrossMarginPct, decimal? MarkupPct,
    string Status, IReadOnlyList<string> Missing);

public sealed record MinimumPrice(
    decimal? Price, decimal? CommercialFloor, decimal? ContributionFloor, bool Feasible, bool Complete, string Binding, string Note);

public sealed record Health(string Key, string Label);

public sealed record RoundingOption(string Mode, decimal Price, decimal? ContributionMarginPct, decimal? Contribution, bool Allowed);

/// <summary>Conta de preço e proteção de margem. Pura, sem banco.</summary>
public static class PricingGuard
{
    public static readonly decimal[] DefaultBands = [35m, 28m, 23m, 20m];
    public static readonly (string Key, string Label, decimal Pct)[] Strategies =
    [
        ("attraction", "Atração", 20m), ("competitive", "Competitivo", 30m), ("standard", "Padrão", 35m),
        ("premium", "Premium", 50m), ("special", "Especial", 70m), ("custom", "Personalizada", 35m)
    ];
    public static readonly string[] RoundingModes = ["exact", "x.99", "x.90", "x.49", "x.50"];

    private static readonly IProfitabilityEngine Engine = new ProfitabilityEngine();

    public static decimal Cents(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    public static decimal CeilCents(decimal value) => Math.Ceiling(value * 100m) / 100m;

    public static decimal? NetCost(decimal? list, decimal discountPct) => list is { } l ? l * (1m - discountPct / 100m) : null;
    public static decimal FromList(decimal list, decimal surchargePct) => list * (1m + surchargePct / 100m);
    public static decimal? MarkupPct(decimal price, decimal? cost) => cost is > 0m ? (price - cost.Value) / cost.Value * 100m : null;
    public static decimal? GrossMarginPct(decimal price, decimal? cost) => cost is > 0m && price > 0m ? (price - cost.Value) / price * 100m : null;

    /// <summary>
    /// Markup que deve ser gravado junto de um preço: o pedido, se ele realmente gera o preço;
    /// senão o que o preço de fato representa sobre o custo.
    /// </summary>
    public static decimal StoredMarkup(decimal price, decimal cost, decimal requested)
    {
        if (cost <= 0m || price <= 0m || Cents(cost * (1m + requested / 100m)) == price) return requested;
        return Math.Max(0m, Math.Round((price / cost - 1m) * 100m, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>Usa o mesmo motor de resultado do financeiro (04B.2), para as duas telas nunca discordarem.</summary>
    public static PriceScenario Scenario(decimal price, decimal? cost, PricingCosts costs)
    {
        var r = Engine.Evaluate(new OrderEconomics
        {
            Lines = [new EconomicLine(1, "", "", price, 0m, cost, true, 1m)],
            Total = price,
            FeePct = costs.FeePct,
            TaxPct = costs.TaxPct,
            PackagingEstimate = price * costs.PackagingPct / 100m,
            LogisticsEstimate = price * costs.LogisticsPct / 100m,
            OtherCostPerUnit = costs.OtherPerUnit
        });
        var missing = costs.Missing.ToList();
        if (cost is null) missing.Insert(0, "custo da mercadoria");
        var known = missing.Count == 0;
        var contribution = known && cost is { } unit ? Cents(SaleContribution(price, unit, costs)) : (decimal?)null;
        var margin = contribution is { } c && price > 0 ? Cents(c * 100m / price) : (decimal?)null;
        return new PriceScenario(price, cost, r.PaymentFee.Value, r.Taxes.Value, r.Packaging.Value, r.Logistics.Value,
            r.OtherVariable.Value, contribution, margin,
            GrossMarginPct(price, cost) is { } g ? Cents(g) : null, MarkupPct(price, cost) is { } m ? Cents(m) : null,
            known ? "complete" : "partial", missing);
    }

    /// <summary>O que sobra numa venda: cada cobrança arredondada em centavos, como o pagamento faz.</summary>
    private static decimal SaleContribution(decimal price, decimal cost, PricingCosts costs) =>
        price - cost - Cents(price * costs.FeePct!.Value / 100m) - Cents(price * costs.TaxPct!.Value / 100m)
        - Cents(price * costs.PackagingPct!.Value / 100m) - Cents(price * costs.LogisticsPct!.Value / 100m)
        - Cents(costs.OtherPerUnit!.Value);

    /// <summary>Margem com os mesmos centavos da venda, para decidir se passa do mínimo.</summary>
    public static decimal? SaleMarginPct(decimal price, decimal? cost, PricingCosts costs) =>
        cost is null || price <= 0m || costs.Missing.Count > 0 ? null : SaleContribution(price, cost.Value, costs) * 100m / price;

    /// <summary>
    /// Preço mínimo protegido = o maior entre o piso comercial (custo + FloorMarkup) e o menor preço a partir
    /// do qual a margem de contribuição mínima vale de verdade, já com os centavos arredondados.
    /// </summary>
    public static MinimumPrice Minimum(decimal? cost, PricingCosts costs, decimal floorMarkupPct, decimal? minContributionPct)
    {
        if (cost is not > 0m)
            return new MinimumPrice(null, null, null, true, false, "none", "Sem custo cadastrado: não dá para calcular o mínimo.");
        var commercial = Math.Max(Fruvi.Domain.Entities.Product.LowestPrice(cost.Value), CeilCents(cost.Value * (1m + floorMarkupPct / 100m)));
        if (minContributionPct is not { } min)
            return new MinimumPrice(commercial, commercial, null, true, false, "commercial", "Margem de contribuição mínima não definida: vale só o piso sobre o custo.");
        if (costs.Missing.Count > 0)
            return new MinimumPrice(commercial, commercial, null, true, false, "commercial", "Faltam dados (" + string.Join(", ", costs.Missing) + "): vale só o piso sobre o custo.");
        var keep = 1m - (costs.FeePct!.Value + costs.TaxPct!.Value + costs.PackagingPct!.Value + costs.LogisticsPct!.Value + min) / 100m;
        if (keep <= 0m)
            return new MinimumPrice(null, commercial, null, false, true, "none", "Nenhum preço fecha a conta: taxas + tributos + margem desejada passam de 100%.");
        // o arredondamento mexe no máximo uns 2 centavos: procura de cima para baixo o primeiro que falha
        var fixedCost = cost.Value + Cents(costs.OtherPerUnit!.Value);
        var low = Math.Max(0.01m, Math.Floor((fixedCost - 0.03m) / keep * 100m) / 100m);
        var price = CeilCents((fixedCost + 0.03m) / keep);
        while (price - 0.01m >= low && SaleMarginPct(price - 0.01m, cost, costs) >= min) price -= 0.01m;
        return price >= commercial
            ? new MinimumPrice(price, commercial, price, true, true, "contribution", "Garante a margem de contribuição mínima.")
            : new MinimumPrice(commercial, commercial, price, true, true, "commercial", "O piso sobre o custo já é mais alto que o da margem.");
    }

    public static decimal[] Bands(string? csv)
    {
        var parts = (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => decimal.TryParse(p, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : -1m).ToArray();
        return parts.Length == 4 && parts.All(v => v is >= 0 and < 100) && parts.Zip(parts.Skip(1)).All(z => z.First > z.Second) ? parts : DefaultBands;
    }

    public static Health Rate(decimal? marginPct, decimal[] bands, decimal? approvedMinimum)
    {
        if (marginPct is not { } m) return new("pending", "Pendente");
        if (m < 0m) return new("loss", "Prejuízo");
        if (approvedMinimum is { } min && m < min) return new("review", "Revisão");
        if (m > bands[0]) return new("excellent", "Excelente");
        if (m >= bands[1]) return new("healthy", "Saudável");
        if (m >= bands[2]) return new("attention", "Atenção");
        return m >= bands[3] ? new("limit", "Limite") : new("review", "Revisão");
    }

    public static decimal Round(decimal price, string mode, bool down = false)
    {
        var ending = mode switch { "x.99" => 0.99m, "x.90" => 0.90m, "x.49" => 0.49m, "x.50" => 0.50m, _ => -1m };
        if (ending < 0m) return down ? Math.Floor(price * 100m) / 100m : CeilCents(price);
        var candidate = Math.Floor(price) + ending;
        if (down) return candidate <= price ? candidate : candidate - 1m;
        return candidate >= price ? candidate : candidate + 1m;
    }

    /// <summary>Arredonda para cima e, se ficar abaixo do mínimo, sobe até passar. Nunca desce do piso.</summary>
    public static decimal RoundProtected(decimal price, string? mode, decimal? minimum) =>
        Round(Math.Max(price, minimum ?? 0m), mode ?? "exact");

    public static IReadOnlyList<RoundingOption> RoundingOptions(decimal price, decimal? cost, PricingCosts costs, decimal? minimum)
    {
        var list = new List<RoundingOption>();
        void Add(string mode, decimal value)
        {
            if (value <= 0m || list.Any(o => o.Price == value)) return;
            var s = Scenario(value, cost, costs);
            list.Add(new RoundingOption(mode, value, s.ContributionMarginPct, s.Contribution, minimum is null || value >= minimum));
        }
        foreach (var mode in RoundingModes) Add(mode, Round(price, mode));
        Add("x.99 abaixo", Round(price, "x.99", down: true));
        return list.OrderBy(o => o.Price).ToList();
    }

    /// <summary>Quanto a mais precisa vender para manter a mesma contribuição total. Não é previsão de venda.</summary>
    public static decimal? ExtraQuantityPct(decimal? before, decimal? after) =>
        before is > 0m && after is > 0m ? Math.Max(0m, Cents((before.Value / after.Value - 1m) * 100m)) : null;
}
