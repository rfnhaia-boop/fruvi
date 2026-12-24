using System.Globalization;
using System.Text.RegularExpressions;

namespace Fruvi.Algorithms.Profitability;

/// <summary>Quantas unidades de custo uma porção vendida consome.</summary>
public static class CostUnits
{
    private static readonly Regex Weight = new(@"(\d+(?:[.,]\d+)?)\s*(kg|g)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Times = new(@"^(\d{1,3})\s*×\s*(.+)$", RegexOptions.Compiled);
    private static readonly Regex Pack = new(@"^(\d{1,3})\s*(un\b|×)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static decimal? Kg(string? text)
    {
        var m = Weight.Match((text ?? "").Split('·')[0].Trim());
        if (!m.Success) return null;
        var value = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return m.Groups[2].Value.Equals("kg", StringComparison.OrdinalIgnoreCase) ? value : value / 1000m;
    }

    public static bool IsBox(string? label) => (label ?? "").Split('·')[0].Trim().Equals("Caixa fechada", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ex.: "500g" de um produto vendido por "1 kg" = 0,5. O preço com desconto por peso não entra aqui:
    /// o que sai do estoque é o peso real.
    /// </summary>
    public static (decimal Units, decimal? WeightKg) PerPortion(string saleMode, string productUnit, string? label)
    {
        var portion = (label ?? "").Split('·')[0].Trim();
        if (portion.Length == 0) portion = productUnit.Trim();
        // "2× 500g" = duas vezes a porção de 500g
        if (Times.Match(portion) is { Success: true } times && !portion.Equals(productUnit.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            var count = int.Parse(times.Groups[1].Value, CultureInfo.InvariantCulture);
            var (each, weight) = PerPortion(saleMode, productUnit, times.Groups[2].Value);
            return (each * count, weight * count);
        }
        if (string.Equals(saleMode, "kg", StringComparison.OrdinalIgnoreCase) && (Kg(portion) ?? Kg(productUnit)) is not null)
        {
            var basis = Kg(productUnit) ?? 1m;
            var kg = Kg(portion) ?? basis;
            return (kg / (basis > 0 ? basis : 1m), kg);
        }
        if (portion.Equals(productUnit.Trim(), StringComparison.OrdinalIgnoreCase)) return (1m, null);
        var wanted = Pack.Match(portion);
        var sold = Pack.Match(productUnit.Trim());
        if (!wanted.Success) return (1m, null);
        var per = sold.Success ? int.Parse(sold.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
        return (int.Parse(wanted.Groups[1].Value, CultureInfo.InvariantCulture) / (decimal)Math.Max(1, per), null);
    }
}

/// <summary>Classifica cada tarifa informada pelo provedor. O que não é conhecido pede revisão humana.</summary>
public static class GatewayFeeClassifier
{
    public sealed record Fee(string Type, string Payer, decimal Amount);
    public sealed record Classified(string Type, string Payer, string Kind, decimal Amount);
    /// <summary>OurCost = soma do que foi cobrado de nós; NeedsReview = há algo que não sabemos ler.</summary>
    public sealed record Outcome(IReadOnlyList<Classified> Items, decimal OurCost, bool NeedsReview, string Note);

    public static string KindOf(string type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "mercadopago_fee" => "processing",
        "financing_fee" => "financing",
        "application_fee" => "application",
        "coupon_fee" or "discount_fee" => "discount",
        "shipping_fee" => "shipping",
        _ => "unknown"
    };

    public static Outcome Classify(IEnumerable<Fee> fees)
    {
        // nada é juntado por valor igual: cada tarifa informada conta uma vez
        var items = fees.Select(f => new Classified(f.Type, (f.Payer ?? "").Trim().ToLowerInvariant(), KindOf(f.Type), f.Amount)).ToList();
        var notes = new List<string>();
        foreach (var i in items)
        {
            if (i.Kind == "unknown") notes.Add($"tarifa desconhecida \"{i.Type}\"");
            if (i.Payer is not ("collector" or "payer")) notes.Add($"sem quem paga em \"{i.Type}\"");
            if (i.Amount < 0) notes.Add($"valor negativo em \"{i.Type}\"");
        }
        return new(items, items.Where(i => i.Payer == "collector").Sum(i => i.Amount), notes.Count > 0, string.Join("; ", notes));
    }
}

/// <summary>Períodos no fuso de São Paulo.</summary>
public static class FinanceRanges
{
    public sealed record Range(DateOnly From, DateOnly To, string Label)
    {
        public bool Contains(DateOnly day) => day >= From && day <= To;
        public int Days => To.DayNumber - From.DayNumber + 1;
    }

    private static readonly TimeZoneInfo? Zone = FindZone();

    private static TimeZoneInfo? FindZone()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        return null;
    }

    public static DateTime Local(DateTime utc)
    {
        var value = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return Zone is null ? value.AddHours(-3) : TimeZoneInfo.ConvertTimeFromUtc(value, Zone);
    }

    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(Local(utc));

    public static Range? Parse(string? range, DateOnly? from, DateOnly? to, DateTime nowUtc)
    {
        var today = Day(nowUtc);
        return (range ?? "30d").ToLowerInvariant() switch
        {
            "today" => new(today, today, "Hoje"),
            "yesterday" => new(today.AddDays(-1), today.AddDays(-1), "Ontem"),
            "7d" => new(today.AddDays(-6), today, "Últimos 7 dias"),
            "15d" => new(today.AddDays(-14), today, "Últimos 15 dias"),
            "30d" => new(today.AddDays(-29), today, "Últimos 30 dias"),
            "90d" => new(today.AddDays(-89), today, "Últimos 90 dias"),
            "month" => new(new DateOnly(today.Year, today.Month, 1), today, "Este mês"),
            "all" => new(new DateOnly(2026, 1, 1), today, "Desde o começo"),
            "custom" when from is { } a && to is { } b && a <= b && b.DayNumber - a.DayNumber <= 731 => new(a, b, "Período escolhido"),
            _ => null
        };
    }

    /// <summary>Parte de uma despesa mensal que cai dentro do período (proporcional aos dias).</summary>
    public static decimal Prorate(decimal amount, DateOnly competence, Range range)
    {
        var first = new DateOnly(competence.Year, competence.Month, 1);
        var days = DateTime.DaysInMonth(first.Year, first.Month);
        var last = first.AddDays(days - 1);
        var start = range.From > first ? range.From : first;
        var end = range.To < last ? range.To : last;
        return end < start ? 0m : amount * (end.DayNumber - start.DayNumber + 1) / days;
    }
}

public static class Breakeven
{
    public const int MinSample = 5;

    public sealed record Result(decimal? RequiredRevenue, int? OrdersPerMonth, int? OrdersPerDay, decimal? Remaining, int Sample, decimal? AverageContribution, decimal? ContributionRatio, string? Reason);

    /// <param name="contribution">Margem de contribuição somada da amostra (só pedidos com dados completos).</param>
    public static Result Project(decimal fixedMonthly, decimal contribution, decimal revenue, int sample, int? operatingDays, decimal contributionMonthToDate)
    {
        Result No(string why, decimal? avg = null, decimal? ratio = null) => new(null, null, null, fixedMonthly > 0 ? Math.Max(0, Math.Round(fixedMonthly - contributionMonthToDate, 2, MidpointRounding.AwayFromZero)) : null, sample, avg, ratio, why);
        if (fixedMonthly <= 0) return No("Lance as despesas do mês para calcular.");
        if (sample < MinSample) return No($"Precisa de pelo menos {MinSample} pedidos com dados completos (há {sample}).");
        var average = contribution / sample;
        var share = revenue > 0 ? contribution / revenue : (decimal?)null;
        if (average <= 0 || share is null or <= 0) return No("Cada pedido está deixando zero ou prejuízo: vender mais não cobre as despesas.", Math.Round(average, 2, MidpointRounding.AwayFromZero), share);
        var orders = (int)Math.Ceiling(fixedMonthly / average);
        return new(Math.Round(fixedMonthly / share.Value, 2, MidpointRounding.AwayFromZero), orders, operatingDays is > 0 ? (int)Math.Ceiling(orders / (decimal)operatingDays.Value) : null,
            Math.Max(0, Math.Round(fixedMonthly - contributionMonthToDate, 2, MidpointRounding.AwayFromZero)), sample, Math.Round(average, 2, MidpointRounding.AwayFromZero), Math.Round(share.Value, 4),
            operatingDays is > 0 ? null : "Informe os dias de operação para ver pedidos por dia.");
    }
}
