using System.Globalization;
using System.Text;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Catalog;
using Fruvi.Infrastructure.Persistence;

namespace Fruvi.Api.Money;

/// <summary>Peso e quantidades vendidas. Cada medida tem a sua conta: quilo não soma com maço, nem maço com bandeja.</summary>
public static class WeightReport
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["kg"] = "Quilos", ["un"] = "Unidades", ["bandeja"] = "Bandejas", ["maco"] = "Maços", ["caixa"] = "Caixas", ["pacote"] = "Pacotes",
        ["saco"] = "Sacos", ["duzia"] = "Dúzias", ["conjunto"] = "Embalagens"
    };
    public static string Label(string measure) => Labels.GetValueOrDefault(measure, measure);

    /// <param name="PerUnit">Faturamento por quilo ou por unidade daquela medida, já sem as devoluções.</param>
    /// <param name="KnownQuantity">Quanto da quantidade tem custo conhecido; a contribuição por quilo usa só esta parte.</param>
    public sealed record Total(string Measure, string Label, decimal Quantity, decimal? PackKg, decimal Revenue, decimal? PerUnit,
        decimal? Contribution, decimal? ContributionPerUnit, decimal KnownQuantity, int Orders);
    public sealed record ProductTotal(string Id, string Name, string Category, Total Total);
    public sealed record Slice(string Key, string Label, IReadOnlyList<Total> Totals);
    public sealed record Report(string From, string To, int Orders, IReadOnlyList<Total> Totals, IReadOnlyList<ProductTotal> Products, IReadOnlyList<Slice> Categories,
        IReadOnlyList<Slice> Periods, string Step, decimal LooseReturns, int EstimatedLines, IReadOnlyList<object> CategoryOptions);

    private static Total Sum(string measure, IReadOnlyCollection<SoldLine> lines)
    {
        var quantity = Math.Round(lines.Sum(l => l.Quantity), 3);
        var revenue = lines.Sum(l => l.Revenue - l.Returned);
        var known = lines.Where(l => l.Contribution is not null).ToList();
        var knownQuantity = Math.Round(known.Sum(l => l.Quantity), 3);
        decimal? contribution = known.Count == 0 ? null : ProfitabilityEngine.Cents(known.Sum(l => l.Contribution!.Value));
        return new(measure, Label(measure), quantity, lines.Any(l => l.PackKg is not null) ? Math.Round(lines.Sum(l => l.PackKg ?? 0m), 3) : null,
            ProfitabilityEngine.Cents(revenue), quantity > 0 ? ProfitabilityEngine.Cents(revenue / quantity) : null,
            contribution, knownQuantity > 0 ? ProfitabilityEngine.Cents(contribution!.Value / knownQuantity) : null, knownQuantity, lines.Select(l => l.OrderId).Distinct().Count());
    }

    private static List<Total> ByMeasure(IEnumerable<SoldLine> lines) =>
        lines.GroupBy(l => l.Measure).Select(g => Sum(g.Key, g.ToList())).OrderBy(t => t.Measure == "kg" ? 0 : 1).ThenByDescending(t => t.Quantity).ToList();

    public static async Task<Report> BuildAsync(FruviDbContext db, FinanceRanges.Range range, string basis, string? category, string? product, CancellationToken ct)
    {
        var (all, loose, _) = await SoldQuantities.LoadAsync(db, range, basis, ct);
        var categories = (await CatalogService.CategoriesAsync(db, ct)).ToDictionary(c => c.Key, c => c.Name);
        var of = db.Products.Select(p => new { p.Id, p.Category }).ToDictionary(p => p.Id, p => p.Category);
        string Category(SoldLine l) => of.GetValueOrDefault(l.ProductId, "");
        var filtered = !string.IsNullOrEmpty(category) || !string.IsNullOrEmpty(product);
        var lines = all.Where(l => (string.IsNullOrEmpty(category) || Category(l) == category) && (string.IsNullOrEmpty(product) || l.ProductId == product)).ToList();

        var days = range.To.DayNumber - range.From.DayNumber + 1;
        var step = days <= 31 ? "day" : days <= 120 ? "week" : "month";
        DateOnly Start(DateOnly d) => step == "day" ? d : step == "week" ? d.AddDays(-(((int)d.DayOfWeek + 6) % 7)) : new DateOnly(d.Year, d.Month, 1);
        string Name(string key) => key.Length == 0 ? "Fora do catálogo" : categories.GetValueOrDefault(key, key);

        return new Report(range.From.ToString("yyyy-MM-dd"), range.To.ToString("yyyy-MM-dd"), lines.Select(l => l.OrderId).Distinct().Count(), ByMeasure(lines),
            lines.GroupBy(l => (l.ProductId, l.Measure)).Select(g => new ProductTotal(g.Key.ProductId, g.Last().Name, Name(Category(g.First())), Sum(g.Key.Measure, g.ToList())))
                .OrderBy(p => p.Total.Measure == "kg" ? 0 : 1).ThenBy(p => p.Total.Label).ThenByDescending(p => p.Total.Quantity).ThenBy(p => p.Name).ToList(),
            lines.GroupBy(Category).Select(g => new Slice(g.Key, Name(g.Key), ByMeasure(g))).OrderByDescending(s => s.Totals.Sum(t => t.Revenue)).ToList(),
            lines.GroupBy(l => Start(l.Day)).OrderBy(g => g.Key).Select(g => new Slice(g.Key.ToString("yyyy-MM-dd"), g.Key.ToString(step == "month" ? "MM/yyyy" : "dd/MM"), ByMeasure(g))).ToList(),
            step, filtered ? 0m : ProfitabilityEngine.Cents(loose), lines.Count(l => l.Estimated),
            all.Select(Category).Distinct().Select(k => (object)new { key = k, name = Name(k) }).ToList());
    }

    /// <summary>Planilha privada, uma linha por produto e medida. Número com vírgula, como o Excel em português espera.</summary>
    public static string Csv(Report r)
    {
        var br = CultureInfo.GetCultureInfo("pt-BR");
        var csv = new StringBuilder("produto;categoria;medida;quantidade;peso_na_embalagem_kg;pedidos;faturamento;faturamento_por_medida;contribuicao;contribuicao_por_medida;quantidade_com_custo\n");
        string Cell(object? value)
        {
            if (value is decimal d) return d.ToString("0.###", br);
            var text = Convert.ToString(value, br) ?? "";
            if (text.Length > 0 && "=+-@".Contains(text[0])) text = "'" + text;
            return text.IndexOfAny([';', '"', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }
        foreach (var p in r.Products)
            csv.AppendJoin(';', new object?[] { p.Name, p.Category, p.Total.Label, p.Total.Quantity, p.Total.PackKg, p.Total.Orders, p.Total.Revenue, p.Total.PerUnit, p.Total.Contribution, p.Total.ContributionPerUnit, p.Total.KnownQuantity }.Select(Cell)).Append('\n');
        return csv.ToString();
    }
}
