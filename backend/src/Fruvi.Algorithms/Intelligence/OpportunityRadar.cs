using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Fruvi.Algorithms.Pricing;

namespace Fruvi.Algorithms.Intelligence;

/// <summary>Tudo o que o radar precisa saber de um produto, já calculado pelos outros motores.</summary>
public sealed record RadarProduct
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required decimal Price { get; init; }
    public required decimal? Cost { get; init; }
    public decimal? PreviousCost { get; init; }
    public DateOnly? CostDate { get; init; }
    public required decimal? Minimum { get; init; }
    public decimal? MaxDiscountPct { get; init; }
    /// <summary>Vendido em 30 dias, na unidade do preço.</summary>
    public decimal Sold30 { get; init; }
    public required MarketReading Market { get; init; }
    public decimal? Median { get; init; }
    public DateOnly? NewestReference { get; init; }
    public required BuyingResult Buying { get; init; }
    public string OrdersClass { get; init; } = "";
    public string ContributionClass { get; init; } = "";
    public string Quadrant { get; init; } = "";
    public int OrdersBefore { get; init; }
    public int OrdersRecent { get; init; }
    /// <summary>Quantas vezes apareceu na loja; nulo = a loja não registrou exibições.</summary>
    public int? Impressions { get; init; }
    public decimal? CostChange30Pct { get; init; }
    public decimal? SupplierChange30Pct { get; init; }
}

/// <param name="Key">tipo:produto. É por ela que a decisão fica guardada.</param>
/// <param name="Simulated">Para onde o valor iria se a ação fosse feita. Simulação, não previsão.</param>
/// <param name="MonthlyImpact">Contribuição a mais em 30 dias vendendo a mesma quantidade; nulo quando não dá para calcular.</param>
public sealed record Opportunity(string Key, string Kind, string Title, string ProductId, string Product, string Diagnosis, IReadOnlyList<string> Evidence,
    string Action, string ActionLabel, string ValueLabel, decimal? Current, decimal? Simulated, decimal? MonthlyImpact, string Confidence, string Priority, int Score,
    DateOnly Date, DateOnly ValidUntil, string Fingerprint);

/// <summary>Junta os sinais dos motores em uma lista curta e em ordem de importância. Pura: não grava e não muda preço.</summary>
public static class OpportunityRadar
{
    public const int ValidDays = 7;

    /// <summary>Peso de partida de cada tipo. O dinheiro envolvido soma até 40; pouca confiança tira 15.</summary>
    private static readonly Dictionary<string, (int Weight, string Title)> Kinds = new()
    {
        ["below_minimum"] = (60, "Abaixo do preço mínimo"),
        ["negotiate"] = (45, "Custo precisa ser negociado"),
        ["supplier_spike"] = (40, "Fornecedor subiu acima do normal"),
        ["losing_share"] = (40, "Caro e vendendo menos"),
        ["popular_low_profit"] = (35, "Vende muito e deixa pouco"),
        ["very_below"] = (35, "Muito abaixo do mercado"),
        ["cost_dropped"] = (30, "O custo caiu"),
        ["research_after_table"] = (25, "Tabela nova pede pesquisa"),
        ["low_exposure"] = (25, "Deixa muito e aparece pouco"),
        ["can_discount"] = (20, "Pode receber desconto"),
        ["presentation"] = (15, "Apresentação impede comparar"),
        ["no_reference"] = (15, "Sem preço de mercado recente"),
        ["combine"] = (20, "Saem juntos")
    };
    public static IReadOnlyCollection<string> KindKeys => Kinds.Keys;

    private sealed record Draft(string Kind, RadarProduct P, string Diagnosis, string[] Evidence, string Action, string ActionLabel, string ValueLabel,
        decimal? Current, decimal? Simulated, decimal? Impact, string Confidence);

    public static IReadOnlyList<Opportunity> Build(IReadOnlyList<RadarProduct> products, PricingCosts costs, decimal[] bands, BasketResult? basket, IReadOnlyDictionary<string, string> names, DateOnly today)
    {
        var drafts = products.SelectMany(p => Of(p, costs, bands, today)).ToList();
        if (basket is { Enough: true })
            foreach (var pair in basket.Pairs.Where(b => b.Evidence == "strong").Take(5))
                if (products.FirstOrDefault(p => p.Id == pair.A) is { } a)
                    drafts.Add(new("combine", a, $"Quem leva {a.Name} também leva {names.GetValueOrDefault(pair.B, pair.B)} em {Pct(pair.ConfidencePct)} das vezes.",
                        [$"Vieram juntos em {pair.Orders} pedidos, {Num(pair.Lift)} vezes mais que o acaso.", "Isso mostra que saem juntos, não que um causa a venda do outro."],
                        "review", "Ver na aba Sacola", "Pedidos com os dois", pair.Orders, null, null, "medium"));

        var top = drafts.Select(d => Math.Abs(d.Impact ?? 0m)).DefaultIfEmpty(0m).Max();
        return drafts.Select(d =>
        {
            var (weight, title) = Kinds[d.Kind];
            var score = weight + (top > 0m ? (int)Math.Round(Math.Abs(d.Impact ?? 0m) * 40m / top) : 0) - (d.Confidence is "low" or "none" ? 15 : 0);
            var raw = FormattableString.Invariant($"{d.Kind}|{d.P.Id}|{d.P.Price:0.00}|{d.P.Cost ?? 0m:0.0000}|{d.P.Median ?? 0m:0.00}|{d.P.Market.Key}|{d.P.Quadrant}");
            return new Opportunity(d.Kind + ":" + d.P.Id, d.Kind, title, d.P.Id, d.P.Name, d.Diagnosis, d.Evidence, d.Action, d.ActionLabel, d.ValueLabel, d.Current, d.Simulated,
                d.Impact, d.Confidence, score >= 55 ? "high" : score >= 30 ? "medium" : "low", score, today, today.AddDays(ValidDays),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16]);
        }).OrderByDescending(o => o.Score).ThenByDescending(o => Math.Abs(o.MonthlyImpact ?? 0m)).ThenBy(o => o.Key, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<Draft> Of(RadarProduct p, PricingCosts costs, decimal[] bands, DateOnly today)
    {
        decimal? Gain(decimal price, decimal? cost) =>
            PricingGuard.Scenario(price, cost, costs).Contribution is { } after && PricingGuard.Scenario(p.Price, p.Cost, costs).Contribution is { } now && p.Sold30 > 0m
                ? PricingGuard.Cents((after - now) * p.Sold30) : null;
        var enoughMarket = p.Market.Key is not ("insufficient" or "expired");

        var below = p.Minimum is { } min && p.Price < min;
        if (below)
            yield return new("below_minimum", p, $"O preço é {Brl(p.Price)} e o mínimo protegido é {Brl(p.Minimum!.Value)}.",
                p.Cost is { } c0 && p.Price < c0 ? [$"O custo é {Brl(c0)}: cada venda sai com prejuízo."] : [$"O custo é {Brl(p.Cost ?? 0m)}."],
                "price", "Rever o preço na Caixa de aprovação", "Preço", p.Price, p.Minimum, Gain(p.Minimum.Value, p.Cost), "high");

        if (p.Buying.Key == "negotiate")
            yield return new("negotiate", p, p.Buying.Text, [.. p.Buying.Evidence], "supplier", "Falar com o fornecedor", "Custo", p.Cost,
                p.Cost - (p.Buying.SavingPerUnit ?? p.Buying.Negotiate), p.Buying.SavingPerUnit is { } save && p.Sold30 > 0m ? PricingGuard.Cents(save * p.Sold30) : null, p.Buying.Confidence);

        if (p.CostChange30Pct is { } mine && p.SupplierChange30Pct is { } usual && mine > 0m && mine >= usual + 10m)
            yield return new("supplier_spike", p, $"O custo subiu {Pct(mine)} em 30 dias. A média do mesmo fornecedor foi {Pct(usual)}.",
                [$"Custo de hoje: {Brl(p.Cost ?? 0m)}."], "supplier", "Pedir explicação ou outra cotação", "Custo", p.Cost, p.PreviousCost,
                p.PreviousCost is { } old && p.Cost is { } nowCost && old < nowCost && p.Sold30 > 0m ? PricingGuard.Cents((nowCost - old) * p.Sold30) : null, "medium");

        if (p.Market.Key is "above" or "very_above" && p.OrdersBefore >= 10 && p.OrdersRecent <= p.OrdersBefore * 0.8m)
        {
            var target = Math.Max(PricingGuard.Cents(p.Median!.Value * (1m + bands[2] / 100m)), p.Minimum ?? 0m);
            yield return new("losing_share", p, $"{p.Market.Text} Os pedidos caíram de {p.OrdersBefore} para {p.OrdersRecent} na metade mais nova do período.",
                [p.Market.DataWhy + ".", "A queda pode ter outro motivo: falta, feriado ou estação."], "price", "Simular um preço menor", "Preço", p.Price, target < p.Price ? target : null, null, p.Market.DataConfidence);
        }

        // sobe só com mercado de verdade: mediana de várias lojas, nunca um concorrente caro
        if (p.Market.Key == "very_below" && !below)
        {
            var target = PricingGuard.Cents(p.Median!.Value * (1m + bands[1] / 100m));
            if (target > p.Price)
                yield return new("very_below", p, p.Market.Text, [p.Market.DataWhy + ".", $"O preço do meio do mercado é {Brl(p.Median.Value)}."],
                    "price", "Simular um preço maior", "Preço", p.Price, target, Gain(target, p.Cost), p.Market.DataConfidence);
        }

        if (p.OrdersClass == "A" && p.ContributionClass is "C" or "negative")
            yield return new("popular_low_profit", p, "Está entre os mais pedidos e entre os que menos deixam contribuição.",
                    [$"Classe A em pedidos e {(p.ContributionClass == "C" ? "C" : "negativa")} em contribuição.", "Pode ser um produto de atração de propósito: confira a estratégia dele."],
                    "price", "Simular preço ou custo", "Preço", p.Price, null, null, "medium");

        if (p.PreviousCost is > 0m && p.Cost is { } paid && paid < p.PreviousCost.Value * 0.97m && p.CostDate is { } day && today.DayNumber - day.DayNumber <= 14)
            yield return new("cost_dropped", p, $"O custo caiu de {Brl(p.PreviousCost.Value)} para {Brl(paid)}.",
                ["Dá para guardar a diferença ou baixar o preço e ficar mais competitivo.", enoughMarket ? p.Market.Text : "Sem mercado comparável para ajudar a escolher."],
                "simulate", "Simular as duas opções", "Custo", paid, null, p.Sold30 > 0m ? PricingGuard.Cents((p.PreviousCost.Value - paid) * p.Sold30) : null, "high");

        if (p.CostDate is { } changed && p.PreviousCost is not null && today.DayNumber - changed.DayNumber <= 7 && p.NewestReference is { } newest && newest < changed)
            yield return new("research_after_table", p, $"O custo mudou em {changed:dd/MM} e o último preço de mercado é de {newest:dd/MM}.", ["O mercado pode ter mudado junto com a tabela."],
                "research", "Pedir pesquisa nova", "Dias desde a pesquisa", today.DayNumber - newest.DayNumber, null, null, "high");

        if (p.Quadrant == "low_high")
            yield return new("low_exposure", p, "Deixa boa contribuição, mas aparece em poucos pedidos.",
                [p.Impressions is { } seen ? $"Foi mostrado {seen} vezes na loja em 30 dias." : "A loja ainda não registrou quantas vezes ele foi mostrado."],
                "review", "Pensar em destaque ou cesta", "Pedidos", p.OrdersBefore + p.OrdersRecent, null, null, p.Impressions is null ? "low" : "medium");

        if (p.MaxDiscountPct is >= 10m && !below && p.ContributionClass is "A" or "B" && p.Market.Key is "above" or "very_above")
            yield return new("can_discount", p, $"Aguenta até {Pct(p.MaxDiscountPct.Value)} de desconto sem furar o mínimo e está acima do mercado.", [p.Market.DataWhy + "."],
                "simulate", "Simular uma promoção", "Preço", p.Price, p.Minimum, null, p.Market.DataConfidence);

        if (p.Market.GradeA + p.Market.GradeB == 0 && p.Market.GradeC > 0)
            yield return new("presentation", p, $"Há {p.Market.GradeC} preço(s) de mercado, mas em outra apresentação.", ["Vender também na apresentação do mercado permitiria comparar."],
                "review", "Rever a apresentação", "Referências aproximadas", p.Market.GradeC, null, null, "medium");
        else if (!enoughMarket)
            yield return new("no_reference", p, p.Market.Text, [p.Market.DataWhy + "."], "research", "Pedir pesquisa", "Lojas comparáveis", p.Market.GradeA + p.Market.GradeB, null, null, "high");
    }

    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private static string Brl(decimal v) => "R$ " + v.ToString("0.00", Br);
    private static string Pct(decimal v) => v.ToString("0.#", Br) + "%";
    private static string Num(decimal v) => v.ToString("0.#", Br);
}
