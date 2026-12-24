using System.Text.Json;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Purchasing;

/// <summary>Contas de compra. Tudo em decimal, com 4 casas nos custos intermediários.</summary>
public static class PurchasingMath
{
    public static decimal R4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);
    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static decimal Net(decimal listPrice, decimal discountPct) =>
        R4(listPrice * (1m - Math.Clamp(discountPct, 0m, 100m) / 100m));

    /// <summary>Venda sugerida: preço de tabela mais o acréscimo da política.</summary>
    public static decimal SuggestedSale(decimal listPrice, decimal surchargePct) => R2(listPrice * (1m + surchargePct / 100m));

    public sealed record Result(decimal Profit, decimal? MarkupPct, decimal? MarginPct, decimal Contribution, bool ContributionPartial);

    public static Result Profit(decimal sale, decimal cost, CommercialPolicy policy)
    {
        var profit = R4(sale - cost);
        var fee = policy.PaymentFeePct is { } pct ? sale * pct / 100m : 0m;
        return new(profit,
            cost > 0 ? R2(profit / cost * 100m) : null,
            sale > 0 ? R2(profit / sale * 100m) : null,
            R4(profit - fee - (policy.OtherCostPerUnit ?? 0m)),
            policy.PaymentFeePct is null || policy.OtherCostPerUnit is null);
    }

    public static decimal Floor(decimal cost, CommercialPolicy policy) => Math.Max(Product.LowestPrice(cost), R2(cost * (1m + policy.FloorMarkupPct / 100m)));

    public sealed record BoxAdvice(
        decimal Demand, decimal BoxUnitCost, decimal? LooseUnitCost, decimal? SavingPerUnit, decimal? SavingPct,
        decimal? LooseOnlyCost, decimal BoxOnlyCost, int Boxes, decimal LooseQty, decimal Bought, decimal Excess,
        decimal Total, decimal? Saving, decimal ExcessValue, bool RecommendBox);

    /// <summary>
    /// Melhor combinação de caixas e avulso para uma demanda. Os custos já vêm líquidos.
    /// A sobra só conta a favor na parte que se informou que vai ser aproveitada (padrão: nada).
    /// </summary>
    public static BoxAdvice Box(decimal demand, decimal? looseUnitCost, decimal boxCost, decimal boxContent, decimal useExcessPct = 0m)
    {
        if (demand <= 0 || boxContent <= 0 || boxCost <= 0) throw new ArgumentException("Informe demanda, preço e conteúdo da caixa.");
        var perUnit = boxCost / boxContent;
        var maxBoxes = (int)Math.Ceiling(demand / boxContent);
        if (maxBoxes > 100_000) throw new ArgumentException("Demanda grande demais.");

        (decimal Score, int Boxes, decimal Loose, decimal Total, decimal Excess)? best = null;
        for (var n = looseUnitCost is null ? maxBoxes : 0; n <= maxBoxes; n++)
        {
            var loose = Math.Max(0m, demand - n * boxContent);
            var excess = Math.Max(0m, n * boxContent - demand);
            var total = n * boxCost + loose * (looseUnitCost ?? 0m);
            var score = total - excess * perUnit * Math.Clamp(useExcessPct, 0m, 100m) / 100m;
            if (best is null || score < best.Value.Score || (score == best.Value.Score && excess < best.Value.Excess))
                best = (score, n, loose, total, excess);
        }
        var b = best!.Value;
        var looseOnly = looseUnitCost is { } l ? R4(demand * l) : (decimal?)null;
        return new(demand, R4(perUnit), looseUnitCost is { } u ? R4(u) : null,
            looseUnitCost is { } v ? R4(v - perUnit) : null,
            looseUnitCost is > 0m ? R2((looseUnitCost.Value - perUnit) / looseUnitCost.Value * 100m) : null,
            looseOnly, R4(maxBoxes * boxCost), b.Boxes, b.Loose, b.Boxes * boxContent + b.Loose, b.Excess, R4(b.Total),
            looseOnly is { } lo ? R4(lo - b.Total) : null, R4(b.Excess * perUnit), b.Boxes > 0);
    }

    public static string? Patch(CommercialPolicy policy, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return "Envie os campos que quer mudar.";
        var changes = new List<Action>();
        foreach (var p in body.EnumerateObject())
        {
            var isNull = p.Value.ValueKind == JsonValueKind.Null;
            decimal value = 0m;
            if (p.Name is "version") continue;
            if (!isNull && (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDecimal(out value) || value < 0 || value > 100000))
                return $"Valor inválido em {p.Name}.";
            var percent = p.Name.EndsWith("Pct", StringComparison.Ordinal);
            if (!isNull && percent && value > 1000) return $"Valor inválido em {p.Name}.";
            decimal? next = isNull ? null : value;
            // campo que não veio não muda; "null" explícito apaga (menos os dois obrigatórios)
            switch (p.Name)
            {
                case "surchargeOnListPct" when !isNull: changes.Add(() => policy.SurchargeOnListPct = value); break;
                case "floorMarkupPct" when !isNull && value < Product.MinMarkupPct:
                    return $"O mínimo sobre o custo é {Product.MinMarkupPct:0}%: menos que isso deixa menos de {Product.MinSaleMarginPct:0}% da venda com a Fruvi.";
                case "floorMarkupPct" when !isNull: changes.Add(() => policy.FloorMarkupPct = value); break;
                case "surchargeOnListPct" or "floorMarkupPct": return "Esse campo não pode ser removido.";
                case "paymentFeePct": changes.Add(() => policy.PaymentFeePct = next); break;
                case "otherCostPerUnit": changes.Add(() => policy.OtherCostPerUnit = next); break;
                case "pixFeePct": changes.Add(() => policy.PixFeePct = next); break;
                case "cardFeePct": changes.Add(() => policy.CardFeePct = next); break;
                case "cashFeePct": changes.Add(() => policy.CashFeePct = next); break;
                case "installmentFeePct": changes.Add(() => policy.InstallmentFeePct = next); break;
                case "taxPct": changes.Add(() => policy.TaxPct = next); break;
                case "packagingPerOrder": changes.Add(() => policy.PackagingPerOrder = next); break;
                case "logisticsPerOrder": changes.Add(() => policy.LogisticsPerOrder = next); break;
                case "minContributionMarginPct": changes.Add(() => policy.MinContributionMarginPct = next); break;
                case "maxDiscountPct" when isNull || value <= 100: changes.Add(() => policy.MaxDiscountPct = next); break;
                case "costIncreaseLimitPct": changes.Add(() => policy.CostIncreaseLimitPct = next); break;
                case "operatingDaysPerMonth" when isNull || (value >= 1 && value <= 31 && value == decimal.Truncate(value)):
                    changes.Add(() => policy.OperatingDaysPerMonth = next is { } days ? (int)days : null); break;
                case "maxDiscountPct" or "operatingDaysPerMonth": return $"Valor inválido em {p.Name}.";
                default: return $"Campo desconhecido: {p.Name}.";
            }
        }
        // só grava depois de tudo conferido
        foreach (var change in changes) change();
        return null;
    }
}
