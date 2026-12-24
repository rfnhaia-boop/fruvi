using System.Text.RegularExpressions;
using Fruvi.Algorithms.Purchasing;

namespace Fruvi.Algorithms.Catalog;

/// <summary>
/// Busca do catálogo: acento, plural, abreviação e um erro de digitação. Apelido e variedade só contam
/// quando a equipe cadastrou — "prata" nunca acha "nanica". A loja repete estas regras no navegador.
/// </summary>
public static partial class CatalogText
{
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NotWord();

    private static readonly Dictionary<string, string> Short = new()
    {
        ["bdj"] = "bandeja", ["band"] = "bandeja", ["cx"] = "caixa", ["pct"] = "pacote", ["sc"] = "saco", ["dz"] = "duzia",
        ["und"] = "unidade", ["un"] = "unidade", ["mc"] = "maco", ["kgs"] = "kg", ["quilo"] = "kg", ["kilo"] = "kg", ["gr"] = "g"
    };
    private static readonly HashSet<string> Filler = ["de", "da", "do", "a", "o", "e", "com", "sem"];

    /// <summary>"Maçãs", "maca" e "maçã" viram "maca"; "limões" vira "limao".</summary>
    public static string Singular(string word)
    {
        if (word.Length <= 3) return word;
        if (word.EndsWith("oes") || word.EndsWith("aes")) return word[..^3] + "ao";
        if (word.EndsWith("ais")) return word[..^2] + "l";
        if (word.EndsWith("res") || word.EndsWith("zes")) return word[..^2];
        if (word.EndsWith("ns")) return word[..^2] + "m";
        return word.EndsWith('s') ? word[..^1] : word;
    }

    public static List<string> Words(string? text) =>
        NotWord().Split(TableText.Plain(text)).Where(w => w.Length > 0)
            .Select(w => Short.TryGetValue(w, out var full) ? full : Singular(w)).ToList();

    public static string Normalize(string? text) => string.Join(' ', Words(text));

    /// <summary>Quanto o produto combina com a busca; 0 = não combina (todas as palavras precisam bater).</summary>
    public static int Score(string query, string name, IEnumerable<string> aliases, IEnumerable<string> others)
    {
        var words = Words(query).Where(w => !Filler.Contains(w)).ToList();
        if (words.Count == 0) return 0;
        var nameWords = Words(name);
        var aliasWords = aliases.Select(Words).ToList();
        var otherWords = others.SelectMany(Words).ToList();
        var total = 0;
        foreach (var word in words)
        {
            var best = 0;
            if (nameWords.Contains(word)) best = 100;
            else if (nameWords.Any(n => n.StartsWith(word))) best = 80;
            else if (aliasWords.Any(a => a.Any(n => n.StartsWith(word)))) best = 70;
            else if (otherWords.Any(n => n.StartsWith(word))) best = 40;
            else if (word.Length >= 5 && nameWords.Concat(aliasWords.SelectMany(a => a)).Any(n => OneEditAway(word, n))) best = 30;
            if (best == 0) return 0;
            total += best;
        }
        return total / words.Count + (Normalize(name) == string.Join(' ', words) ? 20 : 0);
    }

    public static bool OneEditAway(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (a.Length > b.Length) i++;
            else if (b.Length > a.Length) j++;
            else { i++; j++; }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    /// <summary>Apelidos conhecidos no Brasil. São só SUGESTÃO: só valem depois que a equipe confirma no produto.</summary>
    public static IReadOnlyList<string> SuggestAliases(string name)
    {
        var words = Words(name);
        return Known.Where(k => k.Any(a => Words(a).All(words.Contains))).SelectMany(k => k)
            .Where(a => !Words(a).All(words.Contains)).Distinct().ToList();
    }

    private static readonly string[][] Known =
    [
        ["mandioca", "aipim", "macaxeira"], ["mexerica", "tangerina", "bergamota"], ["mandioquinha", "batata-baroa", "batata salsa"],
        ["abóbora", "jerimum"], ["cheiro-verde", "salsinha com cebolinha"], ["abobrinha", "courgette"], ["maracujá", "fruto da paixão"],
        ["cará", "inhame do norte"], ["vagem", "feijão-verde de vagem"], ["pimenta de cheiro", "pimenta cheirosa"]
    ];
}
