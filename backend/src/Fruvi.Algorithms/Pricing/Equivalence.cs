using System.Globalization;
using System.Text.RegularExpressions;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Pricing;

/// <param name="Grade">A = equivalente, B = comparável com ressalva, C = só aproximada, D = incompatível.</param>
/// <param name="Why">Motivo em português; vazio só no A.</param>
public sealed record EquivalenceResult(string Grade, string Why);

/// <summary>
/// Diz se o preço de fora é do mesmo produto. Lê o nome do anúncio, porque é ali que aparece
/// "pingo doce", "descascado" ou "tipo 6". Só A e B entram na conta. Pura.
/// </summary>
public static partial class Equivalence
{
    /// <summary>Variedades que mudam o preço, por família. "=" junta nomes diferentes da mesma coisa.</summary>
    private static readonly Dictionary<string, string[]> Families = new()
    {
        ["manga"] = ["palmer", "tommy=tomy", "keitt=keit", "espada", "rosa", "haden", "coquinho", "ubá=uba"],
        ["maca"] = ["gala", "fuji", "red=argentina", "granny=verde", "pink", "eva"],
        ["banana"] = ["nanica", "prata", "ouro", "terra", "maca", "figo"],
        ["laranja"] = ["pera", "lima", "bahia", "importada", "seleta", "kinkan"],
        ["uva"] = ["thompson", "vitoria", "niagara", "italia", "rubi", "crimson", "globe", "candy", "cotton", "passa", "cherry"],
        ["batata"] = ["doce", "asterix", "pirulito", "bolinha", "yacon", "baroa=mandioquinha"],
        ["tomate"] = ["italiano", "cereja", "grape", "holandes", "salada=carmem=carmen=debora=longa", "caqui", "sweet", "coquetel"],
        ["cebola"] = ["roxa", "conserva=pirulito", "branca"],
        ["alface"] = ["americana", "crespa", "lisa", "romana", "mimosa", "roxa", "frisee", "salanova"],
        ["abobrinha"] = ["italiana=italia", "brasileira=brasil=menina"],
        ["abobora"] = ["kabotia=cabotia=cabotian=japonesa", "paulista", "moranga", "pescoco=seca"],
        ["pepino"] = ["japones", "caipira", "comum"],
        ["mamao"] = ["formosa", "papaia=papaya"],
        ["melao"] = ["amarelo", "rei", "sapo=pielle", "cantaloupe", "galia", "orange", "redinha", "dino", "espanhol", "gaucho"],
        ["repolho"] = ["verde=branco=liso", "roxo"],
        ["pimentao"] = ["verde", "vermelho", "amarelo", "colorido=misto"],
        ["kiwi"] = ["verde", "gold=sungold=amarelo"],
        ["melancia"] = ["pingo=doce", "baby", "amarela"],
        ["couve"] = ["flor", "manteiga"],
        ["coco"] = ["verde", "seco"],
        ["pera"] = ["park", "williams", "portuguesa", "danjou", "forelle", "rocha", "ercolini", "asiatica"],
        ["limao"] = ["taiti=tahiti", "siciliano", "cravo"],
        ["tangerina"] = ["murcote", "ponkan=poncan", "ole", "cravo"],
        ["alho"] = ["poro"],
        ["ameixa"] = ["rubi=nacional", "seca", "importada", "preta"]
    };

    /// <summary>O que o nome sem variedade quer dizer: "Limão" é o taiti.</summary>
    private static readonly Dictionary<string, string> Usual = new() { ["limao"] = "taiti", ["kiwi"] = "verde" };

    private static readonly string[] Prepared = ["descascad", "ralad", "picad", "fatiad", "cortad", "triturad", "congelad", "frit", "pasta", "juliene", "floret", "processad", "higienizad", "pedaco", "polpa", "debulhad", "cozid", "seca"];
    private static readonly string[] Small = ["mini", "baby"];
    private static readonly string[] Finer = ["premium", "gourmet", "selecao", "reserva"];

    [GeneratedRegex(@"tipo\s*(\d+)")] private static partial Regex Kind();
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(?:a|-|–|/)\s*(\d+(?:[.,]\d+)?)\s*kg")] private static partial Regex Range();
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*kg")] private static partial Regex Weight();
    [GeneratedRegex(@"\d\s*k?g\b")] private static partial Regex Weight1();

    private static string[] Words(string text) => new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    private static decimal Number(string s) => decimal.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture);

    private static HashSet<string> Varieties(string family, string[] words)
    {
        var found = new HashSet<string>();
        foreach (var group in Families[family])
        {
            var names = group.Split('=');
            if (names.Any(n => words.Contains(ResearchQuality.Plain(n)))) found.Add(names[0]);
        }
        return found;
    }

    public static EquivalenceResult Of(Product product, MarketReference r)
    {
        var mine = Words(ResearchQuality.Plain(product.Name).Replace("mexerica", "tangerina"));
        var text = ResearchQuality.Plain(r.ProductName + " " + r.Variety).Replace("mexerica", "tangerina");
        var other = Words(text);
        var caveats = new List<string>();

        // variedade informada que não está no nome nem na lista de sinônimos: não é o mesmo produto
        var said = ResearchQuality.Plain(r.Variety).Replace("mexerica", "tangerina").Trim();
        if (said.Length > 0 && !ResearchQuality.Plain(product.Name).Contains(said)
            && (mine.Length == 0 || !Families.ContainsKey(mine[0]) || Varieties(mine[0], Words(said)).Count == 0)) return new("D", "variedade diferente");

        if (mine.Length > 0 && Families.ContainsKey(mine[0]))
        {
            var family = mine[0];
            var (a, b) = (Varieties(family, mine.Skip(1).ToArray()), Varieties(family, other.Where(w => w != family).ToArray()));
            if (a.Count == 0 && Usual.TryGetValue(family, out var usual)) a.Add(usual);
            if (b.Count > 0 && !a.Overlaps(b)) return new("D", "variedade diferente");
            if (a.Count > 0 && b.Count == 0 && !Usual.ContainsKey(family)) caveats.Add("o anúncio não diz a variedade");
        }

        // "seca" é preparo na ameixa e variedade na abóbora e no coco
        bool Has(string[] words, string mark) => words.Any(w => w.StartsWith(mark, StringComparison.Ordinal)) && !(mark == "seca" && mine[0] is "abobora" or "coco");
        if (Prepared.FirstOrDefault(m => Has(mine, m) != Has(other, m)) is not null) return new("D", "um é inteiro e o outro já vem preparado");
        if (Small.Any(m => mine.Contains(m) != other.Contains(m))) return new("D", "tamanho diferente (mini)");

        var plain = ResearchQuality.Plain(product.Name + " " + product.Unit);
        var (ka, kb) = (Kind().Match(plain), Kind().Match(text));
        if (ka.Success && kb.Success && ka.Groups[1].Value != kb.Groups[1].Value) return new("D", $"tipo {kb.Groups[1].Value} contra tipo {ka.Groups[1].Value}");
        if (ka.Success && !kb.Success) caveats.Add("o anúncio não diz o tipo");

        // inteiro vendido por unidade com faixa de peso: 7 kg não é 10 kg
        if (Range().Match(plain) is { Success: true } range && Weight().Match(text) is { Success: true } w)
        {
            var (low, high, kg) = (Number(range.Groups[1].Value), Number(range.Groups[2].Value), Number(w.Groups[1].Value));
            if (kg < low * 0.9m || kg > high * 1.1m) return new("D", $"peso diferente ({kg.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"))} kg)");
        }

        if (r.NormalPrice <= 0m) return new("C", r.PromoCondition.Length > 0 ? "só tem preço promocional com condição" : "só tem preço promocional");
        var tray = ResearchQuality.Plain(product.Unit).Contains("bandeja") || ResearchQuality.Plain(product.Name).Contains("bandeja");
        if ((r.Packaging == "tray") != tray) return new("C", tray ? "vendido fora de bandeja" : "vendido em bandeja");
        if (Finer.Any(m => other.Contains(m) && !mine.Contains(m))) return new("C", "o anúncio é de linha superior");

        if (r.Packaging == "pack" && !ResearchQuality.Plain(product.Unit).Contains("pacote") && !ResearchQuality.Plain(product.Unit).Contains("saco")) caveats.Add("vendido em pacote fechado");
        if (product.SaleMode == "kg" && r.Packaging == "loose" && other.Any(w => w is "unidade" or "1unidade") && Weight1().IsMatch(text)) caveats.Add("vendido por unidade, com peso aproximado");
        if (r.Confidence != "high") caveats.Add("confiança " + (r.Confidence == "low" ? "baixa" : "média") + " na fonte");
        return caveats.Count == 0 ? new("A", "") : new("B", string.Join("; ", caveats));
    }
}
