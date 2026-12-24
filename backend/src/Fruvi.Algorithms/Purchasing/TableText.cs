using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fruvi.Algorithms.Purchasing;

/// <summary>Uma linha lida de uma tabela, antes de qualquer associação com o catálogo.</summary>
public sealed record ReadLine(
    string Raw, string Name, string Unit, decimal? Price, decimal? Content = null, string ContentUnit = "",
    decimal? BoxPrice = null, decimal? BoxContent = null, decimal? Discount = null, string Code = "", string Variety = "", string Grade = "",
    // só em foto: linha da grade, o que ficou em dúvida ("price:3,50|53,50"), certeza do nome e onde está na imagem
    int Row = -1, string Doubt = "", int? Confidence = null, string Box = "");

/// <summary>Leitura determinística de texto e planilha, nomes e unidades.</summary>
public static partial class TableText
{
    public const int MaxLines = 2000;

    public static string Plain(string? s)
    {
        var sb = new StringBuilder();
        foreach (var c in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static readonly Dictionary<string, string> Units = new()
    {
        ["kg"] = "kg", ["kgs"] = "kg", ["k"] = "kg", ["quilo"] = "kg", ["kilo"] = "kg", ["quilograma"] = "kg",
        ["g"] = "g", ["gr"] = "g", ["grama"] = "g", ["gramas"] = "g",
        ["un"] = "un", ["und"] = "un", ["unid"] = "un", ["unidade"] = "un", ["unidades"] = "un",
        ["maco"] = "maco", ["mc"] = "maco", ["mco"] = "maco", ["molho"] = "maco",
        ["bandeja"] = "bandeja", ["bdj"] = "bandeja", ["band"] = "bandeja", ["bj"] = "bandeja",
        ["pacote"] = "pacote", ["pct"] = "pacote", ["pc"] = "pacote",
        ["saco"] = "saco", ["sc"] = "saco",
        ["caixa"] = "caixa", ["cx"] = "caixa",
        ["duzia"] = "duzia", ["dz"] = "duzia",
        ["conjunto"] = "conjunto", ["cj"] = "conjunto"
    };

    public static string Unit(string? text) => Units.GetValueOrDefault(Plain(text).Trim().TrimEnd('.'), "");

    [GeneratedRegex(@"(?<=\d)(?=[a-z])|(?<=[a-z])(?=\d)")] private static partial Regex DigitLetter();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NotWord();

    /// <summary>"BANANA NANICA", "Banana Nanica Kg" e "Banana Nanica - KG" viram "banana nanica".</summary>
    public static string NameKey(string? name)
    {
        var words = NotWord().Split(DigitLetter().Replace(Plain(name), " ")).Where(w => w.Length > 0).ToList();
        // a unidade solta no fim não distingue produto; "saco 4 kg" sim
        while (words.Count > 1 && words[^1] is "kg" or "un" or "und" or "unid" or "kilo" or "quilo" && !words[^2].All(char.IsDigit))
            words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    private static readonly HashSet<string> Sizes = ["p", "m", "g", "gg", "xg", "pequeno", "pequena", "medio", "media", "grande", "graudo", "grauda", "miudo", "miuda", "mini", "baby"];
    private static readonly HashSet<string> Grades = ["boa", "bom", "extra", "super", "especial", "primeira", "segunda", "comum", "industrial", "premium", "top", "selecionado", "selecionada", "a", "aa", "aaa", "b"];
    private static readonly HashSet<string> Packs = ["cx", "caixa", "bdj", "bandeja", "pct", "pacote", "saco", "sc", "maco", "kg", "g", "gr", "un", "und", "unid", "encomenda"];

    /// <summary>O nome separado em partes: o que é, a classificação e o calibre. "BETERRABA G" e "BETERRABA BOA" têm a mesma base.</summary>
    public sealed record NameParts(string Base, string Grade, string Size)
    {
        public string First => Base.Split(' ')[0];
        public string Variety => Base.Contains(' ') ? Base[(Base.IndexOf(' ') + 1)..] : "";
    }

    public static NameParts Parts(string? name)
    {
        List<string> what = [], grade = [], size = [];
        var words = NameKey(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            // "tipo 12" e "cx 3" são calibre; "cx 6 kg" é embalagem
            if (w is "tipo" or "cx" or "caixa" && i + 1 < words.Length && words[i + 1].All(char.IsDigit) && !(i + 2 < words.Length && words[i + 2] is "kg" or "un" or "und"))
                size.Add($"{(w == "tipo" ? w : "cx")} {words[++i]}");
            else if (i > 0 && Sizes.Contains(w)) size.Add(w);
            else if (i > 0 && Grades.Contains(w)) grade.Add(w);
            else if (Packs.Contains(w) || w.All(char.IsDigit) || w == "tipo") continue;
            else what.Add(w);
        }
        return new(string.Join(' ', what), string.Join(' ', grade), string.Join(' ', size));
    }

    /// <summary>Chave do vínculo: nome mais a embalagem (caixa de 3 e de 4 são coisas diferentes).</summary>
    public static string LinkKey(string name, string unit, decimal? content, string contentUnit) =>
        $"{NameKey(name)}|{(unit is "kg" or "un" ? "" : unit)}|{(content is null || unit is "kg" or "un" ? "" : content.Value.ToString("0.###", CultureInfo.InvariantCulture) + contentUnit)}";

    /// <summary>Aceita "4,80", "4.80", "R$ 1.234,56". Nulo quando não dá para ter certeza.</summary>
    public static decimal? Number(string? text)
    {
        var s = Plain(text).Replace("r$", "").Replace(" ", "").Trim();
        if (s.Length == 0) return null;
        if (s.Contains(',')) s = s.Replace(".", "").Replace(',', '.');
        else if (s.Count(c => c == '.') > 1) s = s.Replace(".", "");
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 1_000_000 ? v : null;
    }

    public sealed record Packaging(string Unit, decimal? Content, string ContentUnit);

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(kg|g|gr|un|und|unid|ovos)\b")] private static partial Regex Measure();

    /// <summary>"30 ovos" são 30 unidades, nunca 30 quilos.</summary>
    private static string MeasureUnit(Match measure) => measure.Groups[2].Value == "ovos" ? "un" : Unit(measure.Groups[2].Value);

    /// <summary>A embalagem do produto do catálogo, a partir de "1 kg", "Maço", "Bandeja 500g", "10 un".</summary>
    public static Packaging ProductPackaging(string? unit, string? saleMode)
    {
        var text = Plain(unit);
        var measure = Measure().Match(text);
        decimal? content = measure.Success ? Number(measure.Groups[1].Value) : null;
        var contentUnit = measure.Success ? MeasureUnit(measure) : "";
        if (contentUnit == "g") (content, contentUnit) = (content / 1000m, "kg");

        var word = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Unit).FirstOrDefault(u => u is not ("" or "kg" or "g" or "un"));
        if (word is not null) return new(word, content, contentUnit);
        if (content is null) return new(saleMode == "un" ? "un" : "kg", null, "");
        if (content == 1m) return new(contentUnit, null, "");
        return new("conjunto", content, contentUnit);
    }

    public sealed record Converted(decimal? Price, string Problem);

    /// <summary>
    /// Leva o preço da unidade de compra para a unidade do produto. Sem saber o conteúdo, não converte.
    /// Problemas: "box_without_content", "unit_mismatch".
    /// </summary>
    public static Converted Convert(decimal price, string unit, decimal? content, string contentUnit, Packaging product)
    {
        if (unit == "g") (price, unit) = (price * 1000m, "kg");
        if (contentUnit == "g") (content, contentUnit) = (content / 1000m, "kg");
        if (unit == "duzia" && content is null) (content, contentUnit) = (12m, "un");
        if (unit.Length == 0) unit = product.Unit;
        // "500 g" na tabela e "Bandeja 500g" no catálogo são a mesma embalagem
        if (unit == "conjunto" && content is not null && content == product.Content && contentUnit == product.ContentUnit)
            return new(PurchasingMath.R4(price), "");

        if (unit == product.Unit)
        {
            var bothKnown = content is not null && product.Content is not null;
            return bothKnown && (content != product.Content || contentUnit != product.ContentUnit)
                ? new(null, "unit_mismatch") : new(PurchasingMath.R4(price), "");
        }
        // comprado em embalagem, vendido por kg ou unidade
        if (product.Unit is "kg" or "un" && unit is not ("kg" or "un"))
        {
            if (content is null or <= 0) return new(null, "box_without_content");
            return contentUnit == product.Unit ? new(PurchasingMath.R4(price / content.Value), "") : new(null, "unit_mismatch");
        }
        // comprado por kg ou unidade, vendido em embalagem de conteúdo conhecido
        if (unit is "kg" or "un" && product.Content is > 0 && product.ContentUnit == unit)
            return new(PurchasingMath.R4(price * product.Content.Value), "");
        return new(null, "unit_mismatch");
    }

    // ---------- leitura ----------

    private static readonly (string Field, string[] Names)[] Headers =
    [
        ("boxprice", ["preco caixa", "valor caixa", "preco da caixa", "valor da caixa", "preco cx", "valor cx", "caixa"]),
        ("boxcontent", ["conteudo caixa", "conteudo da caixa", "peso caixa", "peso da caixa", "kg caixa", "qtd caixa", "conteudo cx", "peso cx"]),
        ("code", ["codigo", "cod", "sku", "ref"]),
        ("name", ["produto", "nome", "descricao", "item", "mercadoria"]),
        ("variety", ["variedade", "tipo"]),
        ("grade", ["classificacao", "classe"]),
        ("unit", ["unidade", "un", "und", "unid", "embalagem"]),
        ("price", ["preco", "valor", "preco avulso", "valor avulso", "avulso", "r$", "preco unitario", "valor unitario",
            "preco kg", "valor kg", "preco do kg", "valor do kg", "preco quilo", "valor quilo", "preco do quilo", "valor do quilo", "preco un", "valor un", "preco und", "valor und", "preco unidade", "valor unidade"]),
        ("content", ["conteudo", "peso", "quantidade", "qtd"]),
        ("discount", ["desconto", "desc"])
    ];

    /// <summary>Nome de coluna conhecido, aceitando uma letra trocada pela leitura da foto ("VALOR K6"). Vazio se não for cabeçalho.</summary>
    public static string HeaderWord(string? text)
    {
        var cell = NotWord().Replace(Plain(text).Replace("r$", " "), " ").Trim();
        if (cell.Length == 0) return "";
        var names = Headers.SelectMany(h => h.Names).ToList();
        if (names.Contains(cell)) return cell;
        var near = names.Where(n => n.Length >= 5 && Distance(n, cell) == 1).Distinct().ToList();
        return near.Count == 1 ? near[0] : "";
    }

    /// <summary>Forma em que letras que a foto confunde ficam iguais (LI e U, 5 e S, 0 e O...). Serve só para comparar, nunca para gravar.</summary>
    public static string LookAlike(string key) => new StringBuilder(key).Replace("li", "u").Replace("rn", "m").Replace('5', 's').Replace('0', 'o').Replace('1', 'i').Replace('8', 'b').Replace('6', 'g').Replace('j', 'i').Replace('l', 'i').ToString();

    /// <summary>Quantas letras é preciso trocar, tirar ou pôr para um texto virar o outro.</summary>
    public static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    private static Dictionary<string, int>? Header(string[] row)
    {
        var map = new Dictionary<string, int>();
        for (var i = 0; i < row.Length; i++)
        {
            var cell = NotWord().Replace(Plain(row[i]).Replace("r$", " "), " ").Trim();
            var field = Headers.FirstOrDefault(h => h.Names.Contains(cell)).Field;
            if (field is not null) map.TryAdd(field, i);
        }
        return map.ContainsKey("name") && (map.ContainsKey("price") || map.ContainsKey("boxprice")) ? map : null;
    }

    /// <summary>"5 KG", "500 GR", "10 UND", "30 OVOS": o preço é do conjunto inteiro, não de um quilo ou uma unidade. "1 KG" é o quilo.</summary>
    private static (string Unit, decimal? Content, string ContentUnit) Bundle(Match measure)
    {
        var unit = MeasureUnit(measure);
        var content = Number(measure.Groups[1].Value);
        return content is null or <= 0 ? (unit, null, "") : content == 1m && unit != "g" ? (unit, null, "") : ("conjunto", content, unit);
    }

    /// <summary>Linhas em colunas (planilha ou CSV). Sem cabeçalho: produto; unidade; preço; preço da caixa; conteúdo.</summary>
    public static List<ReadLine> FromRows(IEnumerable<string[]> rows)
    {
        var list = new List<ReadLine>();
        var numbered = rows.Select((cells, i) => (cells, i)).Where(r => !r.cells.All(string.IsNullOrWhiteSpace)).ToList();
        var filled = numbered.Select(r => r.cells).ToList();
        // o cabeçalho pode vir depois de um título ("Tabela do dia ...")
        var at = filled.Take(6).ToList().FindIndex(r => Header(r) is not null);
        var map = at >= 0 ? Header(filled[at]) : null;
        // coluna "Quantidade" com "KG", "UND", "5 KG" é a unidade de venda
        var unitField = map is not null && !map.ContainsKey("unit") ? "content" : "unit";
        foreach (var (row, index) in numbered.Skip(at + 1))
        {
            var raw = string.Join(" ; ", row.Where(c => c.Length > 0));
            string Cell(string field, int fallback)
            {
                var i = map is null ? fallback : map.GetValueOrDefault(field, -1);
                return i >= 0 && i < row.Length ? row[i].Trim() : "";
            }
            var name = Cell("name", 0);
            if (name.Length == 0) continue;
            // "produto ; preço", sem unidade
            if (map is null && row.Length >= 2 && Unit(row[1]).Length == 0 && Number(row[1]) is { } only)
            {
                list.Add(new ReadLine(raw, name, "", only, Row: index));
                continue;
            }
            var unitText = Cell(unitField, 1);
            if (unitField == "content" && !unitText.Any(char.IsLetter)) unitText = "";
            var unit = Unit(unitText);
            var content = Number(Cell("content", -1));
            var contentUnit = "";
            var amount = Amount().Match(Plain(unitText));
            if (amount.Success) (unit, content, contentUnit) = Bundle(amount);

            var measure = Measure().Match(amount.Success ? "" : Plain(unitText + " " + (unit is "caixa" or "saco" or "bandeja" or "pacote" ? name : "")));
            if (content is null && measure.Success && unit is not ("kg" or "g" or "un"))
                (content, contentUnit) = (Number(measure.Groups[1].Value), MeasureUnit(measure));
            if (unit.Length == 0 && unitText.Length > 0 && !amount.Success) unit = unitText.Split(' ').Select(Unit).FirstOrDefault(u => u.Length > 0) ?? "?";
            var boxText = Cell("boxcontent", 4);
            var boxMeasure = Measure().Match(Plain(boxText));
            var boxContent = boxMeasure.Success ? Number(boxMeasure.Groups[1].Value) : Number(boxText);
            if (content is not null && contentUnit.Length == 0) contentUnit = "kg";
            list.Add(new ReadLine(raw, name, unit, Number(Cell("price", 2)), content, contentUnit,
                Number(Cell("boxprice", 3)), boxContent, Number(Cell("discount", -1)?.Replace("%", "")),
                Cell("code", -1), Cell("variety", -1), Cell("grade", -1), index));
            if (list.Count >= MaxLines) break;
        }
        return list;
    }

    public static List<string[]> Split(string text, char separator)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length && rows.Count <= MaxLines; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add([.. row]); row.Clear(); }
            else if (c != '\r') cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add([.. row]); }
        return rows;
    }

    [GeneratedRegex(@"(?:r\$\s*)?(?<![\d.,])(\d{1,3}(?:\.\d{3})+,\d{1,2}|\d+[.,]\d{1,2})(?![\d.,])|r\$\s*(\d+)", RegexOptions.IgnoreCase)] private static partial Regex Money();
    [GeneratedRegex(@"^\s*(?:kg|g|gr|un|und|unid)\b", RegexOptions.IgnoreCase)] private static partial Regex FollowedByMeasure();
    [GeneratedRegex(@"^\s*(\d+(?:[.,]\d+)?)\s*(kg|g|gr|un|und|unid|ovos)\.?\s*$")] private static partial Regex Amount();
    [GeneratedRegex(@"(?<![\d.,\-/]\s*)(?<![\d.,])(\d+(?:[.,]\d+)?)\s*(kg|g|gr|un|und|unid|ovos)\.?\s*$", RegexOptions.IgnoreCase)] private static partial Regex AmountBeforePrice();
    [GeneratedRegex(@"\b(?:cx|caixa)\b\.?\s*(?:c/|com|de)?\s*(\d+(?:[.,]\d+)?)\s*(kg|un|und|unid)\b", RegexOptions.IgnoreCase)] private static partial Regex BoxOf();

    /// <summary>Texto colado: CSV (com ; , ou tabulação) ou linhas soltas como as de uma mensagem.</summary>
    public static List<ReadLine> FromText(string? text)
    {
        text = (text ?? "").Replace("\r", "");
        var firstLines = text.Split('\n').Where(l => l.Trim().Length > 0).Take(6).ToList();
        // um título solto em cima não esconde as colunas de baixo
        var firstLine = firstLines.Count > 2 && firstLines.Skip(1).All(l => l.Contains(';') || l.Contains('\t')) ? firstLines[1] : firstLines.FirstOrDefault() ?? "";
        var separator = firstLine.Contains(';') ? ';' : firstLine.Contains('\t') ? '\t'
            : firstLine.Count(c => c == ',') >= 2 && Header(firstLine.Split(',')) is not null ? ',' : (char?)null;
        if (separator is { } sep) return FromRows(Split(text, sep));

        var list = new List<ReadLine>();
        var boxColumn = false; // cabeçalho com "valor caixa": o segundo preço da linha é o da caixa
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim().Trim('*', '-', '•', ' ');
            if (line.Length < 3 || list.Count >= MaxLines) continue;
            if (line.Contains(';')) { list.AddRange(FromRows([line.Split(';')])); continue; }

            var box = BoxOf().Match(line);
            var prices = Money().Matches(line).ToList();
            // "1,5 kg" é peso quando há outro valor na linha; sozinho ("7,20 kg") é o preço do quilo
            var onlyPrices = prices.Where(m => m.Value.StartsWith("r$", StringComparison.OrdinalIgnoreCase) || !FollowedByMeasure().IsMatch(line[(m.Index + m.Length)..])).ToList();
            if (onlyPrices.Count > 0) prices = onlyPrices;
            if (prices.Count == 0) // saudação, título: não é item
            {
                var title = Plain(line);
                boxColumn |= title.Contains("caixa") && (title.Contains("valor") || title.Contains("preco") || title.Contains("produto"));
                continue;
            }
            decimal? price = Number(prices[0].Groups[1].Success ? prices[0].Groups[1].Value : prices[0].Groups[2].Value);
            decimal? boxPrice = null, boxContent = null;
            var cut = prices[0].Index;
            if (box.Success && prices.Count > 1)
            {
                var last = prices[^1];
                boxPrice = Number(last.Groups[1].Success ? last.Groups[1].Value : last.Groups[2].Value);
                boxContent = Number(box.Groups[1].Value);
                cut = Math.Min(cut, box.Index);
            }
            else if (boxColumn && prices.Count == 2) boxPrice = Number(prices[1].Groups[1].Success ? prices[1].Groups[1].Value : prices[1].Groups[2].Value);
            var name = line[..cut].Trim(' ', '-', ':', '=', '|', '.', '$');
            if (name.Length < 2) continue;
            var amount = box.Success ? Match.Empty : AmountBeforePrice().Match(name);
            if (amount.Success && amount.Index > 1 && Bundle(Amount().Match(Plain(amount.Value))) is { Unit: "conjunto" } bundle)
            {
                list.Add(new ReadLine(rawLine.Trim(), name[..amount.Index].Trim(' ', '-', ':', '=', '|', '.'), bundle.Unit, price, bundle.Content, bundle.ContentUnit, boxPrice, null));
                continue;
            }

            var words = DigitLetter().Replace(Plain(line), " ").Split(' ', '/', '-').Select(w => Unit(w)).Where(u => u.Length > 0).ToList();
            var package = words.FirstOrDefault(u => u is not ("kg" or "g" or "un"));
            var unit = boxPrice is not null && box.Success ? (words.FirstOrDefault(u => u is "kg" or "un") ?? "kg") : package ?? words.LastOrDefault() ?? "";
            decimal? content = null;
            var contentUnit = "";
            var measure = Measure().Match(Plain(name + " " + line));
            if (!(boxPrice is not null && box.Success) && package is not null && measure.Success)
                (content, contentUnit) = (Number(measure.Groups[1].Value), MeasureUnit(measure));
            // a unidade escrita depois do nome não faz parte do nome
            if (unit is "kg" or "un") name = Regex.Replace(name, @"\s+(kg|un|und|unid)\.?$", "", RegexOptions.IgnoreCase);
            list.Add(new ReadLine(rawLine.Trim(), name, unit, price, content, contentUnit, boxPrice, boxContent));
        }
        return list;
    }
}
