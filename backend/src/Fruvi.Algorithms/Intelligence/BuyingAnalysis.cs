using System.Globalization;
using Fruvi.Algorithms.Pricing;

namespace Fruvi.Algorithms.Intelligence;

public sealed record CostPoint(DateOnly Date, decimal Cost, int SupplierId);
public sealed record WholesalePrice(string Source, string Region, decimal PricePerUnit, DateOnly CollectedOn);

public sealed record BuyingInput
{
    public required DateOnly Today { get; init; }
    public required decimal Price { get; init; }
    public required decimal? Cost { get; init; }
    public required PricingCosts Costs { get; init; }
    public required decimal? TargetMarginPct { get; init; }
    public required decimal FloorMarkupPct { get; init; }
    /// <summary>Custos aprovados, do mais antigo ao mais novo.</summary>
    public required IReadOnlyList<CostPoint> History { get; init; }
    /// <summary>Melhor custo cotado por outro fornecedor, já na unidade de venda, com entrega conhecida.</summary>
    public decimal? BestOtherQuote { get; init; }
    public string BestOtherSupplier { get; init; } = "";
    public IReadOnlyList<WholesalePrice> Wholesale { get; init; } = [];
    public decimal SoldInPeriod { get; init; }
}

/// <param name="Key">good, fair, negotiate, unknown.</param>
public sealed record BuyingResult(
    string Key, string Label, string Text, decimal? MaxCost, string MaxCostRule, decimal? Negotiate, decimal? NegotiatePct,
    decimal? Previous, decimal? Average, decimal? Lowest, IReadOnlyDictionary<int, decimal?> ChangePct,
    decimal? BestOtherQuote, string BestOtherSupplier, decimal? SavingPerUnit, decimal? SavingInPeriod, decimal? MarginNowPct, decimal? MarginAfterPct,
    decimal? WholesaleMedian, decimal? WholesaleDifferencePct, string Confidence, IReadOnlyList<string> Evidence, IReadOnlyList<string> Missing);

/// <summary>Responde "estamos comprando bem?". Compara compra com compra: preço de prateleira nunca entra. Pura.</summary>
public static class BuyingAnalysis
{
    public static readonly int[] Windows = [7, 15, 30, 90];

    /// <summary>
    /// Maior custo que ainda deixa a margem pedida neste preço, com os mesmos centavos da venda e sem furar o piso.
    /// É a conta do preço mínimo ao contrário.
    /// </summary>
    public static (decimal? Cost, string Rule) MaxCost(decimal price, PricingCosts costs, decimal? targetMarginPct, decimal floorMarkupPct)
    {
        if (price <= 0m) return (null, "sem preço de venda");
        var byFloor = Math.Floor(price / (1m + floorMarkupPct / 100m) * 100m) / 100m;
        while (byFloor > 0m && PricingGuard.CeilCents(byFloor * (1m + floorMarkupPct / 100m)) > price) byFloor -= 0.01m;
        if (targetMarginPct is not { } target || costs.Missing.Count > 0) return (byFloor > 0m ? byFloor : null, "só o piso sobre o custo");
        // o que sobra com custo zero, menos a margem pedida
        var room = PricingGuard.Scenario(price, 0m, costs).Contribution!.Value - price * target / 100m;
        var byMargin = Math.Floor(room * 100m) / 100m;
        // o preço mínimo exige que a margem valha dali para cima; os centavos podem pedir 1 ou 2 a menos aqui
        while (byMargin > 0m && byMargin < byFloor && PricingGuard.Minimum(byMargin, costs, floorMarkupPct, target).Price > price) byMargin -= 0.01m;
        if (byMargin <= 0m) return (null, "nenhum custo deixa essa margem neste preço");
        return byMargin < byFloor ? (byMargin, "margem desejada") : (byFloor, "piso sobre o custo");
    }

    public static BuyingResult Analyze(BuyingInput i)
    {
        var missing = new List<string>();
        var evidence = new List<string>();
        var (max, rule) = MaxCost(i.Price, i.Costs, i.TargetMarginPct, i.FloorMarkupPct);
        if (i.TargetMarginPct is null) missing.Add("margem desejada");
        missing.AddRange(i.Costs.Missing);

        var history = i.History.OrderBy(h => h.Date).ToList();
        decimal? CostOn(DateOnly day) => history.LastOrDefault(h => h.Date <= day)?.Cost;
        decimal? Change(decimal? from) => i.Cost is { } c && from is > 0m ? PricingGuard.Cents((c / from.Value - 1m) * 100m) : null;
        var change = Windows.ToDictionary(d => d, d => Change(CostOn(i.Today.AddDays(-d))));
        var previous = history.LastOrDefault(h => h.Cost != i.Cost)?.Cost;
        // a média pesa pelos dias em que cada custo valeu: uma tabela por dia não vale mais que uma por semana
        decimal? average = null;
        if (history.Count > 1)
        {
            decimal sum = 0m, days = 0m;
            for (var k = 0; k < history.Count; k++)
            {
                var until = k + 1 < history.Count ? history[k + 1].Date : i.Today.AddDays(1);
                var length = Math.Max(0, until.DayNumber - history[k].Date.DayNumber);
                sum += history[k].Cost * length; days += length;
            }
            average = days > 0m ? Math.Round(sum / days, 4, MidpointRounding.AwayFromZero) : null;
        }
        var lowest = history.Count > 0 ? history.Min(h => h.Cost) : (decimal?)null;
        var wholesale = i.Wholesale.Count > 0 ? PricingGuard.Cents(ResearchQuality.Median(i.Wholesale.Select(w => w.PricePerUnit))) : (decimal?)null;
        var againstWholesale = wholesale is > 0m && i.Cost is { } cost0 ? PricingGuard.Cents((cost0 / wholesale.Value - 1m) * 100m) : (decimal?)null;

        BuyingResult Say(string key, string label, string text, string confidence)
        {
            // para onde dá para levar o custo: o menor alvo que existe de verdade (outra cotação) ou o teto
            decimal? target = new[] { max, i.BestOtherQuote }.Where(v => v is not null && i.Cost is { } c && v < c).Min();
            var saving = target is { } t && i.Cost is { } now ? i.Cost.Value - t : (decimal?)null;
            decimal? gap = i.Cost is { } c1 && max is { } m1 && c1 > m1 ? c1 - m1 : 0m;
            return new(key, label, text, max, rule, i.Cost is null || max is null ? null : gap,
                i.Cost is > 0m && max is not null ? PricingGuard.Cents(gap!.Value * 100m / i.Cost.Value) : null, previous, average, lowest, change,
                i.BestOtherQuote, i.BestOtherSupplier, saving, saving is { } s ? PricingGuard.Cents(s * i.SoldInPeriod) : null,
                i.Cost is null ? null : PricingGuard.Scenario(i.Price, i.Cost, i.Costs).ContributionMarginPct,
                target is null ? null : PricingGuard.Scenario(i.Price, target, i.Costs).ContributionMarginPct,
                wholesale, againstWholesale, confidence, evidence, missing);
        }

        if (i.Cost is not > 0m) { missing.Insert(0, "custo da mercadoria"); return Say("unknown", "Sem custo", "Sem o custo não dá para dizer se a compra é boa.", "none"); }
        var paid = i.Cost.Value;

        // referências de compra: cada uma dá um voto; varejo não vota
        var bad = 0; var good = 0;
        if (max is { } ceiling)
        {
            evidence.Add($"Podemos pagar até {Brl(ceiling)} neste preço de venda ({rule}).");
            if (paid > ceiling) bad += 2;
        }
        if (i.BestOtherQuote is { } quote)
        {
            evidence.Add($"{i.BestOtherSupplier} cotou {Brl(quote)}.");
            if (quote < paid * 0.98m) bad++; else good++;
        }
        else missing.Add("cotação de outro fornecedor");
        if (average is { } avg && history.Count >= 3)
        {
            evidence.Add($"A média histórica é {Brl(avg)}, o menor já pago foi {Brl(lowest!.Value)}.");
            if (paid > avg * 1.10m) bad++; else if (paid <= avg) good++;
        }
        else missing.Add("histórico de pelo menos 3 custos");
        if (wholesale is { } w1)
        {
            evidence.Add($"No atacado público a mediana é {Brl(w1)}.");
            if (paid > w1 * 1.15m) bad++; else if (paid <= w1) good++;
        }
        else missing.Add("referência de atacado");

        var votes = (i.BestOtherQuote is null ? 0 : 1) + (average is not null && history.Count >= 3 ? 1 : 0) + (wholesale is null ? 0 : 1);
        var confidence = votes >= 3 ? "high" : votes == 2 ? "medium" : votes == 1 ? "low" : "none";
        if (max is { } limit && paid > limit)
            return Say("negotiate", "Precisa negociar", $"Pagamos {Brl(paid)} e o preço de venda só aguenta {Brl(limit)}. Faltam {Brl(paid - limit)} por unidade.", confidence == "none" ? "medium" : confidence);
        if (votes == 0) return Say("unknown", "Sem comparação", "O custo cabe no preço, mas não há outra compra para comparar.", "none");
        if (bad > good) return Say("negotiate", "Dá para melhorar", "O custo cabe no preço, mas há sinal de que dá para comprar melhor.", confidence);
        return bad == 0 ? Say("good", "Comprando bem", "O custo cabe no preço e está igual ou melhor que as outras compras que conhecemos.", confidence)
            : Say("fair", "Compra razoável", "Há um sinal a favor e um contra.", confidence);
    }

    private static string Brl(decimal v) => "R$ " + v.ToString("0.00", CultureInfo.GetCultureInfo("pt-BR"));
}
