using System.Globalization;
using Fruvi.Algorithms.Pricing;

namespace Fruvi.Algorithms.Intelligence;

/// <param name="Key">very_below, competitive, aligned, above, very_above, insufficient, expired.</param>
/// <param name="DataConfidence">Qualidade dos dados: quantas lojas, quão iguais e quão novas. Não diz se a sugestão é boa.</param>
public sealed record MarketReading(
    string Key, string Label, string Text, decimal? DifferencePct, decimal? DispersionPct, int? OldestAgeDays,
    string DataConfidence, string DataWhy, int GradeA, int GradeB, int GradeC, int GradeD);

/// <summary>Traduz a comparação de mercado em posição e em português simples. Pura.</summary>
public static class MarketPosition
{
    /// <summary>Demonstração, não decisão: muito abaixo, competitivo, acima, muito acima (em % da mediana).</summary>
    public static readonly decimal[] DefaultBands = [-12m, -3m, 5m, 15m];

    public static decimal[] Bands(string? csv) => Parse(csv) ?? DefaultBands;

    public static decimal[]? Parse(string? csv)
    {
        var parts = (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return null;
        var values = new decimal[4];
        for (var i = 0; i < 4; i++)
            if (!decimal.TryParse(parts[i], NumberStyles.Number, CultureInfo.InvariantCulture, out values[i]) || values[i] is <= -100m or > 500m) return null;
        return values[0] < values[1] && values[1] <= 0m && values[2] >= 0m && values[2] < values[3] ? values : null;
    }

    public static MarketReading Read(MarketSummary market, decimal[] bands, DateOnly today, int minStores)
    {
        int Grade(string g) => market.Items.Count(i => i.Grade == g);
        var (a, b, c, d) = (Grade("A"), Grade("B"), Grade("C"), Grade("D"));
        if (market.Count == 0)
        {
            var expired = market.Items.Any(i => i.Why == "vencida");
            return new(expired ? "expired" : "insufficient", expired ? "Pesquisa vencida" : "Dados insuficientes",
                expired ? "Os preços que temos passaram da validade. Peça uma pesquisa nova."
                : market.Items.Count == 0 ? "Ninguém pesquisou este produto ainda." : "Os preços encontrados são de outra apresentação e não servem de base.",
                null, null, null, "none", expired ? "todas as referências venceram" : "nenhuma referência comparável", a, b, c, d);
        }

        var used = market.Items.Where(i => i.Used).ToList();
        var oldest = used.Max(i => today.DayNumber - i.CollectedOn.DayNumber);
        var spread = market.Median is > 0m ? PricingGuard.Cents((market.Max!.Value - market.Min!.Value) * 100m / market.Median.Value) : (decimal?)null;
        var exact = used.Count(i => i.Grade == "A");
        var enough = market.Count >= minStores;
        var confidence = !enough ? "low" : market.Count >= 3 && exact * 2 >= used.Count && spread <= 60m ? "high" : "medium";
        var why = $"{market.Count} loja(s), {exact} com apresentação idêntica, a mais antiga de {oldest} dia(s), preços variando {Pct(spread ?? 0m)}";

        // acima de 0 = Fruvi mais cara que a mediana
        var diff = market.DifferencePct!.Value;
        var (key, label) = !enough ? ("insufficient", "Dados insuficientes")
            : diff < bands[0] ? ("very_below", "Muito abaixo do mercado")
            : diff < bands[1] ? ("competitive", "Competitivo")
            : diff <= bands[2] ? ("aligned", "Alinhado")
            : diff <= bands[3] ? ("above", "Acima do mercado") : ("very_above", "Muito acima");
        var side = diff == 0m ? "A Fruvi está igual ao preço do meio do mercado" : $"A Fruvi está {Pct(Math.Abs(diff))} {(diff < 0m ? "abaixo" : "acima")} do preço do meio do mercado";
        var text = enough ? side + "." : $"{side}, mas só {market.Count} loja serve de base; o mínimo é {minStores}.";
        return new(key, label, text, diff, spread, oldest, confidence, why, a, b, c, d);
    }

    private static string Pct(decimal v) => v.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR")) + "%";
}
