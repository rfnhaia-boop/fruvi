using System.Globalization;
using System.Text;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Pricing;

public sealed record QualityPart(string Key, string Label, int Points, int Of, string Note);

/// <summary>
/// Avaliação da evidência feita aqui, com regra fixa. A confiança que a ferramenta declara não entra na conta.
/// </summary>
public static class ResearchQuality
{
    public static readonly string[] Official = ["store_site", "public_catalog", "flyer", "store_app"];
    public static readonly string[] SourceTypes = [.. Official, "secondary"];
    public static readonly string[] Conditions = ["none", "club", "min_purchase", "payment", "other"];

    private static readonly HashSet<string> StoreWords =
        ["supermercado", "supermercados", "hipermercado", "hipermercados", "mercado", "mercados", "super", "hiper", "loja", "lojas", "rede", "unidade", "filial", "de", "do", "da", "dos", "ltda", "sa"];
    private static readonly HashSet<string> NameWords =
        ["de", "do", "da", "com", "sem", "kg", "un", "bandeja", "pacote", "granel", "tipo", "unidade", "quilo", "cada", "aprox", "aproximadamente"];

    public static string Plain(string? text) => new string((text ?? "").Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant().Trim();

    private static string[] Words(string? text) =>
        new string(Plain(text).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"Supermercado X", "X Supermercados" e "X Jundiaí" são a mesma loja.</summary>
    public static string StoreKey(string establishment, string city = "")
    {
        var place = Words(city).ToHashSet();
        var all = Words(establishment);
        var core = all.Where(w => !StoreWords.Contains(w) && !place.Contains(w)).ToArray();
        return string.Join(' ', core.Length > 0 ? core : all);
    }

    public static string Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).ToLowerInvariant() : "";

    /// <summary>Só link público, com https, sem usuário nem senha. O servidor nunca abre o endereço.</summary>
    public static bool PublicLink(string url) =>
        url.Length <= 400 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0
        && u.HostNameType == UriHostNameType.Dns && u.Host.Contains('.') && !u.Host.EndsWith('.')
        && !new[] { ".local", ".internal", ".localhost", ".lan", ".home" }.Any(x => u.Host.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Agrupa por loja: mesmo nome, ou páginas do mesmo site oficial, contam uma vez só.
    /// Devolve, para cada posição, o número do grupo.
    /// </summary>
    public static int[] Stores(IReadOnlyList<ResearchFinding> list, string city)
    {
        var group = Enumerable.Range(0, list.Count).ToArray();
        for (var i = 0; i < list.Count; i++)
            for (var j = 0; j < i; j++)
            {
                var sameName = StoreKey(list[i].Establishment, city) == StoreKey(list[j].Establishment, city);
                var sameSite = Official.Contains(list[i].SourceType) && Official.Contains(list[j].SourceType)
                    && Host(list[i].SourceUrl) is { Length: > 0 } h && h == Host(list[j].SourceUrl);
                if (!sameName && !sameSite || group[i] == group[j]) continue;
                var (from, to) = (Math.Max(group[i], group[j]), Math.Min(group[i], group[j]));
                for (var k = 0; k < group.Length; k++) if (group[k] == from) group[k] = to;
            }
        return group;
    }

    /// <summary>O que impede o achado de ser usado. Nulo = pode seguir para a pessoa conferir.</summary>
    public static string? Problem(ResearchFinding f, DateOnly today)
    {
        if (f.Establishment.Length == 0) return "sem estabelecimento";
        if (f.NormalPrice is null && f.PromoPrice is null) return "sem preço";
        if (f.NormalPrice is <= 0m or > 100_000m || f.PromoPrice is <= 0m or > 100_000m) return "preço inválido";
        if (f.NormalPrice is { } n && f.PromoPrice is { } p && p > n) return "promoção mais cara que o preço normal";
        if (f.ConditionType != "none" && f.PromoPrice is null) return "preço com condição veio como preço normal";
        if (f.Unit is not ("kg" or "g" or "un" or "dz")) return "unidade deve ser kg, g, un ou dz";
        if (f.Quantity is not (> 0m and <= 100_000m)) return "quantidade inválida";
        if (f.Packaging is not ("loose" or "tray" or "pack")) return "embalagem deve ser granel, bandeja ou pacote";
        if (f.Classification is not ("conventional" or "organic")) return "tipo deve ser convencional ou orgânico";
        if (f.CollectedOn is not { } day) return "sem data da coleta";
        if (day > today) return "data da coleta no futuro";
        if (f.ValidUntil < day) return "validade antes da coleta";
        if (!PublicLink(f.SourceUrl)) return "link da fonte ausente ou não permitido";
        return f.Evidence.Length == 0 ? "sem evidência" : null;
    }

    public static bool Expired(ResearchFinding f, int maxAgeDays, DateOnly today) =>
        f.CollectedOn is { } d && d.AddDays(maxAgeDays) < today || f.ValidUntil < today;

    /// <summary>Serve de base para comparar: preço normal, varejo, na mesma unidade e dentro da validade.</summary>
    public static bool Usable(ResearchFinding f, int maxAgeDays, DateOnly today) =>
        f.Status is "pending" or "accepted" && f.PricePerUnit > 0m && f.NormalPrice > 0m && !f.Wholesale && !Expired(f, maxAgeDays, today);

    public static decimal Median(IEnumerable<decimal> values)
    {
        var s = values.Order().ToList();
        return s.Count == 0 ? 0m : (s[(s.Count - 1) / 2] + s[s.Count / 2]) / 2m;
    }

    private static bool Close(string a, string b) => a == b || a.Length >= 4 && b.Length >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
        && Math.Abs(a.Length - b.Length) <= 2;

    /// <summary>
    /// Nota de 0 a 100 e avisos dos achados de UM produto. known = preços comparáveis que a Fruvi já tinha, um por loja.
    /// </summary>
    public static void Evaluate(Product product, ResearchItem item, IReadOnlyList<ResearchFinding> all, IReadOnlyDictionary<string, decimal> known,
        ResearchRequest request, decimal lowRatio, decimal highRatio, DateOnly today, Func<IReadOnlyList<QualityPart>, string> write)
    {
        var live = all.Where(f => f.Status is "pending" or "accepted").OrderBy(f => f.Id).ToList();
        foreach (var f in live)
            f.PricePerUnit = MarketPriceComparison.PerProductUnit(product, f.Unit, f.Quantity ?? 0m, f.NormalPrice ?? f.PromoPrice ?? 0m).Price;
        var stores = Stores(live, request.City);
        var usable = live.Select(f => Usable(f, request.MaxAgeDays, today)).ToArray();
        var independent = Enumerable.Range(0, live.Count).Where(i => usable[i]).Select(i => stores[i]).Distinct().Count();

        for (var i = 0; i < live.Count; i++)
        {
            var f = live[i];
            if (f.Status != "pending") continue;
            var flags = new List<string>();
            var parts = new List<QualityPart>();
            void Part(string key, string label, int points, int of, string note = "") => parts.Add(new(key, label, points, of, note));

            // produto
            var wanted = Words(item.Name).Where(w => w.Length >= 3 && !NameWords.Contains(w)).ToArray();
            var seen = Words(f.ProductName + " " + f.Variety);
            var hit = wanted.Count(w => seen.Any(s => Close(w, s)));
            var main = wanted.Length == 0 || seen.Any(s => Close(wanted[0], s));
            if (!main) flags.Add("product");
            var varietyOk = f.Variety.Length == 0
                ? item.Variety.Length == 0 || Plain(f.ProductName).Contains(Plain(item.Variety))
                : Plain(product.Name).Contains(Plain(f.Variety)) || Plain(item.Variety) == Plain(f.Variety);
            if (!varietyOk) flags.Add("variety");
            var product25 = !main ? 0 : (int)Math.Round(25m * (wanted.Length == 0 ? 1m : (decimal)hit / wanted.Length));
            Part("product", "Produto", varietyOk ? product25 : Math.Min(product25, 10), 25, !main ? "o nome do anúncio não bate" : varietyOk ? "" : "variedade diferente ou não informada");

            // apresentação
            var organic = Plain(product.Name).Contains("organic") || item.Classification == "organic";
            var tray = Plain(product.Unit).Contains("bandeja") || Plain(product.Name).Contains("bandeja");
            var unitOk = f.PricePerUnit is not null;
            var packOk = (f.Packaging == "tray") == tray && (f.Classification == "organic") == organic;
            if (!unitOk) flags.Add("unit");
            else if (!packOk) flags.Add("presentation");
            Part("presentation", "Apresentação", unitOk && packOk ? 20 : unitOk ? 8 : 0, 20, !unitOk ? "a unidade não dá para comparar" : packOk ? "" : "embalagem ou tipo diferente");

            // lugar
            var here = Plain(f.Region).Contains(Plain(request.City.Length > 0 ? request.City : request.Region));
            var vague = f.Region.Length == 0 || Words(f.Region).Length <= 1;
            if (!here) flags.Add("region");
            Part("region", "Região", here ? 15 : vague ? 5 : 0, 15, here ? "" : vague ? "cidade não informada" : "outra cidade");

            // data
            var old = Expired(f, request.MaxAgeDays, today);
            if (old) flags.Add("expired");
            Part("recency", "Atualidade", old ? 0 : 15, 15, old ? "passou da validade" : "");

            Part("evidence", "Evidência", f.Evidence.Length >= 15 ? 10 : 5, 10, f.Evidence.Length >= 15 ? "" : "descrição curta");

            // fonte
            var official = Official.Contains(f.SourceType);
            var hostText = Host(f.SourceUrl).Replace("-", "").Replace(".", "");
            var matches = StoreKey(f.Establishment, request.City).Split(' ').Any(w => w.Length >= 3 && hostText.Contains(w));
            if (!official) flags.Add("secondary");
            Part("source", "Fonte", official ? matches ? 10 : 6 : 2, 10, !official ? "fonte secundária" : matches ? "" : "o endereço não mostra o nome da loja");

            // condição
            var condition = f.ConditionType != "none" || f.PromoCondition.Length > 0;
            if (condition) flags.Add("condition");
            if (f.Wholesale) flags.Add("wholesale");
            Part("condition", "Condição", condition || f.Wholesale ? 0 : 5, 5, f.Wholesale ? "atacado" : condition ? "preço com condição" : "");

            // preço fora do padrão, contra as OUTRAS lojas
            if (f.PricePerUnit is { } price)
            {
                var others = Enumerable.Range(0, live.Count).Where(k => usable[k] && stores[k] != stores[i]).GroupBy(k => stores[k])
                    .ToDictionary(g => StoreKey(live[g.Last()].Establishment, request.City), g => live[g.Last()].PricePerUnit!.Value);
                foreach (var (store, value) in known)
                    if (store != StoreKey(f.Establishment, request.City)) others.TryAdd(store, value);
                var median = Median(others.Values);
                if (median > 0m)
                {
                    var ratio = price / median;
                    if (ratio < lowRatio) flags.Add("low");
                    if (ratio > highRatio) flags.Add("high");
                    if (new[] { 0.01m, 0.1m, 10m, 100m }.Any(x => ratio >= x * 0.8m && ratio <= x * 1.25m)) flags.Add("typo");
                }
            }
            if (Enumerable.Range(0, i).Any(k => stores[k] == stores[i])) flags.Add("same_store");
            if (independent < request.MinIndependent) flags.Add("few_sources");
            if (item.Status == "ambiguous") flags.Add("ambiguous");

            f.Quality = parts.Sum(p => p.Points);
            f.Grade = !main || !unitOk || !here && !vague ? "low" : f.Quality >= 80 && official ? "high" : f.Quality >= 55 ? "medium" : "low";
            f.Flags = string.Join(',', flags);
            f.QualityJson = write(parts);
        }
    }
}

/// <summary>Impressão digital de um preço de mercado: repetir o mesmo registro não cria outro.</summary>
public static class MarketFingerprint
{
    public static string Of(MarketReference r) => string.Join('|', new[]
    {
        r.ProductId, ResearchQuality.Plain(r.Establishment), ResearchQuality.Plain(r.ProductName), ResearchQuality.Plain(r.Variety), r.Classification, r.Unit,
        r.Quantity.ToString("0.####", CultureInfo.InvariantCulture), r.Packaging, r.Wholesale ? "1" : "0", r.NormalPrice.ToString("0.00", CultureInfo.InvariantCulture),
        (r.PromoPrice ?? 0m).ToString("0.00", CultureInfo.InvariantCulture), ResearchQuality.Plain(r.PromoCondition), r.CollectedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    });
}
