using Fruvi.Algorithms.Purchasing;
using Fruvi.Domain.Entities;

namespace Fruvi.Api.Purchasing;

/// <summary>Por que uma linha ainda depende de alguém. Uma linha tem um motivo só: o primeiro que precisa ser resolvido.</summary>
public static class PendingReason
{
    public static readonly (string Code, string Label)[] All =
    [
        ("no_price", "Preço ausente"), ("misread", "Texto mal reconhecido"), ("duplicate", "Duplicidade"), ("unit", "Unidade incompatível"), ("package", "Apresentação desconhecida"),
        ("size", "Calibre"), ("variety", "Variedade ou classificação"), ("unlinked", "Produto sem vínculo"), ("new", "Produto novo"), ("suspicious", "Preço suspeito"), ("stale", "Há tabela mais nova")
    ];

    public static string Of(PriceListLine line, Product? product, IReadOnlyCollection<string> flags, IReadOnlyList<Product> catalog, IReadOnlyList<SupplierItem> links)
    {
        if (flags.Contains("no_price")) return "no_price";
        if (flags.Contains("misread")) return "misread";
        if (flags.Contains("duplicate")) return "duplicate";
        if (product is null) return Unlinked(line, catalog, links);
        if (flags.Contains("unit_mismatch")) return "unit";
        if (flags.Contains("box_without_content")) return "package";
        if (flags.Contains("stale")) return "stale";
        return flags.Contains("suspicious") || flags.Contains("over_limit") ? "suspicious" : "";
    }

    private static string Unlinked(PriceListLine line, IReadOnlyList<Product> catalog, IReadOnlyList<SupplierItem> links)
    {
        if (line.Match == "changed")
            return line.Unit is "kg" or "un" or "g" && links.Any(i => i.Key.Split('|')[0] == TableText.NameKey($"{line.Name} {line.Variety} {line.Grade}") && i.Unit is "kg" or "un" or "g") ? "unit" : "package";
        if (line.Confidence is < 45) return "misread";
        var mine = TableText.Parts($"{line.Name} {line.Variety} {line.Grade}");
        var near = catalog.Select(p => TableText.Parts(p.Name)).Where(p => p.First.Length > 0 && p.First == mine.First).ToList();
        if (near.FirstOrDefault(p => p.Base == mine.Base) is { } same)
            return same.Size != mine.Size ? "size" : same.Grade != mine.Grade ? "variety" : "package";
        // mesma palavra com grafia parecida é só falta de vínculo; outra palavra é outra variedade
        if (PriceListService.Suggest(line, catalog) is { Count: > 0 } likely)
        {
            var words = mine.Base.Split(' ');
            if (likely.Any(p => TableText.Parts(p.Name).Base.Split(' ') is var other && (words.All(w => Like(w, other)) || other.All(o => Like(o, words))))) return "unlinked";
        }
        return near.Count > 0 && mine.Variety.Length > 0 ? "variety" : "new";
    }

    private static bool Like(string word, string[] others) => others.Any(o => o == word || o.Length >= 5 && word.Length >= 5 && o[0] == word[0] && (TableText.Distance(o, word) <= 2 || o.StartsWith(word) || word.StartsWith(o)));

    public static List<object> Count(IEnumerable<PriceListService.Row> rows)
    {
        var by = rows.Where(r => r.Reason.Length > 0).GroupBy(r => r.Reason).ToDictionary(g => g.Key, g => g.Count());
        return All.Where(r => by.ContainsKey(r.Code)).Select(r => (object)new { code = r.Code, label = r.Label, count = by[r.Code] }).ToList();
    }
}
