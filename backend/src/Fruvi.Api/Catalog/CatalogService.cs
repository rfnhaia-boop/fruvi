using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Catalog;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Catalog;

/// <summary>Ficha, situação, completude, categorias, perguntas prontas e inventário. Nada daqui publica produto sozinho.</summary>
public static class CatalogService
{
    public sealed record Invalid(string Error, int Status = 400);

    // ---------- ficha ----------

    public static async Task<ProductProfile> ProfileForWriteAsync(FruviDbContext db, string productId, CancellationToken ct)
    {
        var profile = await db.ProductProfiles.FirstOrDefaultAsync(p => p.ProductId == productId, ct);
        if (profile is null) db.ProductProfiles.Add(profile = new ProductProfile { ProductId = productId });
        else profile.Version++;
        profile.UpdatedAtUtc = DateTime.UtcNow;
        profile.UpdatedBy = db.Actor;
        return profile;
    }

    private static readonly (string Json, int Max, Action<ProductProfile, string> Set)[] TextFields =
    [
        ("sku", 40, (p, v) => p.Sku = v), ("supplierName", 120, (p, v) => p.SupplierName = v), ("subcategory", 60, (p, v) => p.Subcategory = v),
        ("variety", 60, (p, v) => p.Variety = v), ("classification", 60, (p, v) => p.Classification = v), ("caliber", 40, (p, v) => p.Caliber = v),
        ("origin", 80, (p, v) => p.Origin = v), ("shortDescription", 160, (p, v) => p.ShortDescription = v), ("purchaseUnit", 40, (p, v) => p.PurchaseUnit = v),
        ("stockUnit", 40, (p, v) => p.StockUnit = v), ("presentation", 40, (p, v) => p.Presentation = v)
    ];

    /// <summary>Muda só o que veio. Descrição completa é a do próprio produto (a que a loja já mostra).</summary>
    public static async Task<Invalid?> SaveProfileAsync(FruviDbContext db, string productId, JsonElement body, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return new("Produto não encontrado.", 404);
        if (body.ValueKind != JsonValueKind.Object) return new("Envie os campos da ficha.");
        var current = await db.ProductProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == productId, ct);
        if (body.TryGetProperty("version", out var v) && v.TryGetInt32(out var version) && version != (current?.Version ?? 0))
            return new("Outra pessoa mudou essa ficha. Recarregue.", 409);
        var profile = await ProfileForWriteAsync(db, productId, ct);

        foreach (var (name, max, set) in TextFields)
            if (body.TryGetProperty(name, out var value))
            {
                var text = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
                if (text.Length > max) return new($"Campo {name} passa de {max} letras.");
                set(profile, text);
            }
        if (body.TryGetProperty("aliases", out var aliases))
        {
            var list = (aliases.ValueKind == JsonValueKind.Array ? aliases.EnumerateArray().Select(a => a.GetString() ?? "") : (aliases.GetString() ?? "").Split(';', ','))
                .Select(a => a.Trim()).Where(a => a.Length is > 1 and <= 40).Distinct(StringComparer.OrdinalIgnoreCase).Take(12);
            profile.Aliases = string.Join(';', list);
        }
        if (body.TryGetProperty("baseKey", out var baseKey)) profile.BaseKey = Slug(baseKey.GetString());
        if (body.TryGetProperty("weightGrams", out var weight))
        {
            if (weight.ValueKind == JsonValueKind.Null) profile.WeightGrams = null;
            else if (weight.TryGetInt32(out var grams) && grams is > 0 and <= 1_000_000) profile.WeightGrams = grams;
            else return new("Peso em gramas inválido.");
        }
        if (body.TryGetProperty("packQuantity", out var pack))
        {
            if (pack.ValueKind == JsonValueKind.Null) profile.PackQuantity = null;
            else if (pack.TryGetDecimal(out var quantity) && quantity is > 0 and <= 100_000) profile.PackQuantity = quantity;
            else return new("Quantidade por embalagem inválida.");
        }
        if (body.TryGetProperty("mainSupplierId", out var main))
        {
            if (main.ValueKind == JsonValueKind.Null) profile.MainSupplierId = null;
            else if (main.TryGetInt32(out var id) && await db.Suppliers.AnyAsync(s => s.Id == id, ct)) profile.MainSupplierId = id;
            else return new("Fornecedor principal não encontrado.");
        }
        if (body.TryGetProperty("altSupplierIds", out var alt) && alt.ValueKind == JsonValueKind.Array)
        {
            var ids = alt.EnumerateArray().Select(a => a.TryGetInt32(out var id) ? id : 0).Where(id => id > 0).Distinct().Take(10).ToList();
            if (await db.Suppliers.CountAsync(s => ids.Contains(s.Id), ct) != ids.Count) return new("Fornecedor alternativo não encontrado.");
            profile.AltSupplierIds = string.Join(';', ids);
        }
        if (body.TryGetProperty("description", out var description))
        {
            var text = description.GetString()?.Trim() ?? "";
            if (text.Length > 1000) return new("Descrição passa de 1000 letras.");
            product.Description = text;
            product.UpdatedAtUtc = DateTime.UtcNow;
        }
        if (profile.Sku.Length > 0 && await db.ProductProfiles.AnyAsync(p => p.Sku == profile.Sku && p.ProductId != productId, ct))
            return new("Já existe produto com esse SKU.", 409);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static string Slug(string? text)
    {
        var key = System.Text.RegularExpressions.Regex.Replace(TableText.Plain(text), "[^a-z0-9]+", "-").Trim('-');
        return key.Length > 60 ? key[..60] : key;
    }

    // ---------- situação ----------

    /// <summary>
    /// Colocar à venda um rascunho pede permissão de publicar; arquivado só volta pela ficha.
    /// Usado por todas as portas que ligam o produto.
    /// </summary>
    public static async Task<Invalid?> GuardActivationAsync(FruviDbContext db, Product product, bool willBeActive, bool canPublish, CancellationToken ct)
    {
        if (!willBeActive || product.Active) return null;
        var state = await db.ProductProfiles.Where(p => p.ProductId == product.Id).Select(p => p.State).FirstOrDefaultAsync(ct) ?? "";
        if (state == "archived") return new("Produto arquivado: reative pela ficha do catálogo.", 409);
        if (CatalogQuality.BeforePublication.Contains(state) && !canPublish) return new("Esse produto ainda não foi publicado. Peça a quem pode publicar.", 403);
        return null;
    }

    public static async Task ClearStateAsync(FruviDbContext db, string productId, CancellationToken ct)
    {
        var profile = await db.ProductProfiles.FirstOrDefaultAsync(p => p.ProductId == productId, ct);
        if (profile is { State.Length: > 0 })
        {
            profile.State = "";
            profile.Version++;
            profile.UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    public static async Task<Invalid?> SetStateAsync(FruviDbContext db, string productId, string state, Func<string, bool> can, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return new("Produto não encontrado.", 404);
        if (state != "active" && !CatalogQuality.States.Contains(state)) return new("Situação inválida.");
        var saved = await db.ProductProfiles.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.State).FirstOrDefaultAsync(ct) ?? "";

        var needed = state == "archived" || saved == "archived" ? Permissions.ProductsArchive
            : state == "active" ? (CatalogQuality.BeforePublication.Contains(saved) ? Permissions.CatalogPublish : Permissions.StockEdit)
            : product.Active ? Permissions.StockEdit : Permissions.ProductsEdit;
        if (!can(needed)) return new("Você não tem permissão para mudar essa situação.", 403);
        if (state == "active" && product.Price <= 0) return new("Coloque um preço antes de publicar.");
        if (product.Active && CatalogQuality.BeforePublication.Contains(state)) return new("Produto à venda não volta a rascunho: pause primeiro.");

        var profile = await ProfileForWriteAsync(db, productId, ct);
        profile.State = state == "active" ? "" : state;
        product.Active = state == "active";
        product.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Produto com venda, custo ou vínculo registrado é arquivado, nunca apagado.</summary>
    public static async Task<bool> HasHistoryAsync(FruviDbContext db, string productId, CancellationToken ct) =>
        await db.Orders.AnyAsync(o => o.LineItems.Any(l => l.ProductId == productId), ct)
        || await db.ProductCostHistory.AnyAsync(h => h.ProductId == productId, ct)
        || await db.PriceHistory.AnyAsync(h => h.ProductId == productId, ct)
        || await db.SupplierItems.AnyAsync(i => i.ProductId == productId, ct);

    // ---------- lista ----------

    public sealed record Row(
        string Id, string Name, string Category, string Unit, string SaleMode, decimal Price, decimal? Cost, bool Active,
        string State, string StateLabel, string ImageKey, string ImageUrl, string ImageStatus, bool SharedImage, bool LowResolution,
        int Percent, IReadOnlyList<CatalogQuality.Missing> Pending, int MissingRequired, string BaseKey, ProductProfile Profile,
        IReadOnlyList<string> SuggestedAliases);

    public static async Task<List<Row>> RowsAsync(FruviDbContext db, bool withCosts, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var profiles = await db.ProductProfiles.AsNoTracking().ToDictionaryAsync(p => p.ProductId, ct);
        var images = await ImageLibrary.LoadAsync(db, ct);
        var users = products.GroupBy(ImageLibrary.KeyOf).ToDictionary(g => g.Key, g => g.Count());
        return products.Select(p =>
        {
            var profile = profiles.GetValueOrDefault(p.Id) ?? new ProductProfile { ProductId = p.Id, Version = 0 };
            var key = ImageLibrary.KeyOf(p);
            images.TryGetValue(key, out var image);
            var (state, label) = CatalogQuality.State(p.Active, Supply.Out(p, DateTime.UtcNow), profile.State);
            var quality = CatalogQuality.Evaluate(new(p.Name, p.Category, p.Unit, p.Price, p.Cost, p.Description, profile.Presentation,
                image is { Broken: false }, image is { Status: "approved" }, p.Supplier.Length > 0 || profile.MainSupplierId is not null,
                CatalogQuality.BeforePublication.Contains(state)));
            return new Row(p.Id, p.Name, p.Category, p.Unit, p.SaleMode, p.Price, withCosts && p.Cost > 0 ? p.Cost : null, p.Active, state, label,
                key, image?.Url ?? "", image?.Status ?? "missing", users.GetValueOrDefault(key) > 1, image?.LowResolution ?? false,
                quality.Percent, withCosts ? quality.Pending : quality.Pending.Where(x => x.Key is not ("cost" or "supplier")).ToList(),
                quality.MissingRequired, profile.BaseKey, withCosts ? profile : WithoutSupplier(profile), CatalogText.SuggestAliases(p.Name)
                    .Where(a => !profile.Aliases.Split(';').Contains(a, StringComparer.OrdinalIgnoreCase)).ToList());
        }).ToList();
    }

    private static ProductProfile WithoutSupplier(ProductProfile p)
    {
        p.SupplierName = ""; p.MainSupplierId = null; p.AltSupplierIds = ""; p.PurchaseUnit = "";
        return p;
    }

    // ---------- cadastro rápido ----------

    public sealed record DraftRequest(string? Name, string? Unit, string? SaleMode, string? Category, int? PriceListId, int? LineId, string? BaseKey);

    /// <summary>Cria um rascunho (fora da loja). Vindo de uma linha do fornecedor, aproveita o que já está escrito nela.</summary>
    public static async Task<(string? Id, Invalid? Error)> CreateDraftAsync(FruviDbContext db, DraftRequest req, CancellationToken ct)
    {
        var name = req.Name?.Trim() ?? "";
        var unit = req.Unit?.Trim() ?? "";
        var saleMode = req.SaleMode;
        var profile = new ProductProfile { State = "draft", BaseKey = Slug(req.BaseKey), UpdatedBy = db.Actor };
        var supplierLabel = "";
        PriceListLine? line = null;
        PriceList? list = null;
        if (req.LineId is { } lineId)
        {
            line = await db.PriceListLines.FirstOrDefaultAsync(l => l.Id == lineId && l.PriceListId == req.PriceListId, ct);
            list = line is null ? null : await db.PriceLists.FirstOrDefaultAsync(l => l.Id == line.PriceListId, ct);
            if (line is null || list is null || list.Status == "cancelled") return (null, new("Linha da tabela não encontrada.", 404));
            if (line.ProductId.Length > 0 && await db.Products.AnyAsync(p => p.Id == line.ProductId, ct)) return (null, new("Essa linha já está ligada a um produto.", 409));
            var written = string.Join(' ', new[] { line.Name, line.Variety, line.Grade }.Where(x => x.Length > 0));
            if (name.Length == 0) name = TitleCase(written);
            if (unit.Length == 0) (unit, saleMode) = UnitOf(line);
            var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == list.SupplierId, ct);
            profile.SupplierName = written.Length > 120 ? written[..120] : written;
            profile.MainSupplierId = supplier?.Id;
            profile.Variety = line.Variety;
            profile.Classification = line.Grade;
            profile.PurchaseUnit = line.Content is { } c ? $"{line.Unit} {c:0.###} {line.ContentUnit}".Trim() : line.Unit;
            supplierLabel = supplier?.Name ?? "";
        }
        if (name.Length is < 2 or > 120) return (null, new("Informe o nome do produto."));
        if (unit.Length is 0 or > 40) return (null, new("Informe a unidade de venda."));
        var key = CatalogText.Normalize(name);
        var products = await db.Products.AsNoTracking().Select(p => new { p.Id, p.Name, p.Unit }).ToListAsync(ct);
        if (products.FirstOrDefault(p => CatalogText.Normalize(p.Name) == key && p.Unit.Equals(unit, StringComparison.OrdinalIgnoreCase)) is { } same)
            return (null, new($"Já existe \"{same.Name}\" nessa unidade.", 409));
        var id = Slug(name);
        if (products.Any(p => p.Id == id)) id = $"{id}-{Slug(unit)}";
        if (id.Length == 0 || products.Any(p => p.Id == id)) id = $"{id}-{Guid.NewGuid():N}"[..Math.Min(40, id.Length + 7)];

        db.Products.Add(new Product
        {
            Id = id, Name = name, Unit = unit, SaleMode = saleMode is "kg" or "un" ? saleMode : unit.EndsWith("kg", StringComparison.OrdinalIgnoreCase) && unit.StartsWith('1') ? "kg" : "un",
            Category = string.IsNullOrWhiteSpace(req.Category) ? "outros" : req.Category.Trim(), Active = false, Price = 0m, Cost = 0m, Stock = 0, Supplier = supplierLabel
        });
        profile.ProductId = id;
        db.ProductProfiles.Add(profile);
        if (line is not null)
        {
            (line.ProductId, line.Match, line.Status) = (id, "manual", "pending");
            list!.Version++;
        }
        await db.SaveChangesAsync(ct);
        return (id, null);
    }

    public static string TitleCase(string text)
    {
        var words = text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select((w, i) => i > 0 && w is "de" or "da" or "do" or "e" ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    public static (string Unit, string SaleMode) UnitOf(PriceListLine line)
    {
        var size = line.Content is { } c ? $"{c:0.###}{(line.ContentUnit == "un" ? " un" : line.ContentUnit)}" : "";
        return line.Unit switch
        {
            "kg" or "" => ("1 kg", "kg"),
            "un" => ("1 un", "un"),
            "maco" => ("Maço", "un"),
            "duzia" => ("Dúzia", "un"),
            var other => ($"{char.ToUpperInvariant(other[0])}{other[1..]} {size}".Trim(), "un")
        };
    }

    // ---------- categorias ----------

    private static readonly CatalogCategory[] DefaultCategories =
    [
        // a mesma ordem que a loja já mostra
        New("frutas", "Frutas", "catFrutas", 1), New("citricas", "Cítricas", "catCitricas", 2), New("tropicais", "Tropicais", "catTropicais", 3),
        New("folhas", "Verduras", "catFolhas", 4), New("legumes", "Legumes", "catLegumes", 5), New("raizes", "Raízes", "catRaizes", 6),
        New("temperos", "Temperos", "catTemperos", 7), New("dia-a-dia", "Dia a dia", "banana", 8), New("vermelhas", "Vermelhas", "morango", 9),
        New("outros", "Ovos e grãos", "catOvos", 10), New("cestas", "Cestas", "cestaFrutas", 11),
        New("ovos", "Ovos", "", 12, false), New("castanhas", "Castanhas e grãos", "", 13, false),
        New("selecionados", "Produtos selecionados", "", 14, false), New("kits", "Kits", "", 15, false)
    ];

    private static CatalogCategory New(string key, string name, string image, int order, bool visible = true) =>
        new() { Key = key, Name = name, ImageKey = image, Order = order, Visible = visible };

    /// <summary>Padrão do sistema + o que a equipe mudou + categorias que já existem em produtos.</summary>
    public static async Task<List<CatalogCategory>> CategoriesAsync(FruviDbContext db, CancellationToken ct)
    {
        var all = DefaultCategories.ToDictionary(c => c.Key);
        foreach (var saved in await db.CatalogCategories.AsNoTracking().ToListAsync(ct)) all[saved.Key] = saved;
        foreach (var key in await db.Products.AsNoTracking().Select(p => p.Category).Distinct().ToListAsync(ct))
            if (!all.ContainsKey(key)) all[key] = New(key, TitleCase(key.Replace('-', ' ')), "", 50);
        return all.Values.OrderBy(c => c.Order).ThenBy(c => c.Name).ToList();
    }

    public sealed record CategoryRequest(string? Key, string? Name, string? ImageKey, string? Icon, int? Order, bool? Visible, bool? Featured, string? ParentKey);

    public static async Task<Invalid?> SaveCategoryAsync(FruviDbContext db, CategoryRequest req, CancellationToken ct)
    {
        var all = await CategoriesAsync(db, ct);
        var name = req.Name?.Trim();
        var key = Slug(string.IsNullOrWhiteSpace(req.Key) ? name : req.Key);
        if (req.Key is not null && all.Any(c => c.Key == req.Key)) key = req.Key;
        if (key.Length == 0) return new("Informe o nome da categoria.");
        var current = all.FirstOrDefault(c => c.Key == key);
        if (current is null && string.IsNullOrWhiteSpace(name)) return new("Informe o nome da categoria.");
        if (name is { Length: > 40 }) return new("Nome passa de 40 letras.");
        if (name is not null && all.Any(c => c.Key != key && CatalogText.Normalize(c.Name) == CatalogText.Normalize(name)))
            return new("Já existe uma categoria com esse nome.", 409);
        if (req.ImageKey?.Trim() is { Length: > 0 } image && !ImageLibrary.App.ContainsKey(image) && !await db.MediaAssets.AnyAsync(m => m.Key == image, ct))
            return new("Imagem não encontrada.");
        var parent = req.ParentKey ?? current?.ParentKey ?? "";
        if (parent.Length > 0 && (parent == key || !all.Any(c => c.Key == parent && c.ParentKey.Length == 0))) return new("Categoria principal inválida.");

        var row = await db.CatalogCategories.FirstOrDefaultAsync(c => c.Key == key, ct);
        if (row is null)
        {
            row = new CatalogCategory { Key = key, Name = current?.Name ?? name!, ImageKey = current?.ImageKey ?? "", Order = current?.Order ?? 50, Visible = current?.Visible ?? true };
            db.CatalogCategories.Add(row);
        }
        row.Name = name is { Length: > 0 } ? name : row.Name;
        row.ImageKey = req.ImageKey?.Trim() ?? row.ImageKey;
        row.Icon = req.Icon?.Trim() is { Length: <= 8 } icon ? icon : row.Icon;
        row.Order = req.Order is >= 0 and <= 999 ? req.Order.Value : row.Order;
        row.Visible = req.Visible ?? row.Visible;
        row.Featured = req.Featured ?? row.Featured;
        row.ParentKey = parent;
        row.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return null;
    }

    // ---------- buscas sem resultado ----------

    public sealed record Miss(string Term, int Count, DateTime LastAtUtc);

    /// <summary>Telefone, documento ou e-mail digitado na busca não é guardado.</summary>
    public static string? SafeQuery(string? query) =>
        query is null || query.Contains('@') || query.Count(char.IsDigit) >= 6 ? null : query;

    /// <summary>
    /// Vem da coleta que já existe (só de quem autorizou). Mostra 90 dias, juntando "lichia" e "Lichias",
    /// e some da lista o que a busca já passou a achar.
    /// </summary>
    public static async Task<List<Miss>> MissesAsync(FruviDbContext db, CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-90);
        var rows = await db.ShopEvents.AsNoTracking().Where(e => e.EventType == "search_no_result" && e.Query != null && e.OccurredAtUtc >= since)
            .GroupBy(e => e.Query!).Select(g => new { Query = g.Key, Count = g.Count(), Last = g.Max(e => e.OccurredAtUtc) }).ToListAsync(ct);
        var names = await db.Products.AsNoTracking().Where(p => p.Active).Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        var aliases = await db.ProductProfiles.AsNoTracking().ToDictionaryAsync(p => p.ProductId, p => p.Aliases, ct);
        return rows.Where(r => SafeQuery(r.Query) is not null).GroupBy(r => CatalogText.Normalize(r.Query)).Where(g => g.Key.Length >= 3)
            .Where(g => !names.Any(p => CatalogText.Score(g.Key, p.Name, aliases.GetValueOrDefault(p.Id, "").Split(';'), []) > 0))
            .Select(g => new Miss(g.Key, g.Sum(x => x.Count), g.Max(x => x.Last)))
            .OrderByDescending(m => m.Count).ThenByDescending(m => m.LastAtUtc).Take(50).ToList();
    }

    // ---------- perguntas para o Ilustrador ----------

    public sealed record Item(string Id, string Name, string Detail);
    public sealed record Query(string Key, string Question, IReadOnlyList<Item> Items);

    public static async Task<List<Query>> QueriesAsync(FruviDbContext db, CancellationToken ct)
    {
        var rows = await RowsAsync(db, false, ct);
        var images = await ImageLibrary.LoadAsync(db, ct);
        var names = rows.GroupBy(r => r.ImageKey).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(r => r.Name)));
        var live = rows.Where(r => r.State != "archived").ToList();
        List<Item> Of(Func<Row, bool> filter, Func<Row, string> detail) => live.Where(filter).Select(r => new Item(r.Id, r.Name, detail(r))).ToList();
        var awaited = ImageLibrary.StillAwaited(images.Values).Select(a => new Item(a.ProductIds.FirstOrDefault() ?? "", a.Label,
            string.Join(" · ", new[] { "imagem ainda não recebida", a.Note, a.Keep.Length > 0 ? "não substituir: " + string.Join(", ", a.Keep) : "" }.Where(x => x.Length > 0)))).ToList();
        return
        [
            new("missing", "Quais produtos estão sem foto?", Of(r => r.ImageStatus == "missing", r => r.Unit)),
            new("replace", "Quais imagens precisam de substituição?", Of(r => r.ImageStatus == "rejected" || images.GetValueOrDefault(r.ImageKey)?.Broken == true,
                r => images.GetValueOrDefault(r.ImageKey)?.RejectReason ?? "arquivo quebrado")),
            new("duplicates", "Quais fotos estão duplicadas?", ImageLibrary.Duplicates(images.Values)
                .Select(g => new Item(g[0], string.Join(" = ", g), string.Join(" | ", g.Select(k => names.GetValueOrDefault(k, "sem uso"))))).ToList()),
            new("own_image", "Quais apresentações precisam de imagem própria?", Of(r => r.SharedImage, r => $"{r.Unit} · divide a foto com: {names[r.ImageKey]}")),
            new("approval", "Quais imagens aguardam aprovação?", Of(r => r.ImageStatus == "pending", r => r.ImageKey)),
            new("quality", "Quais produtos têm baixa qualidade técnica de imagem?", Of(r => r.LowResolution,
                r => images.GetValueOrDefault(r.ImageKey) is { } i ? $"{i.Width}×{i.Height}" : "")),
            new("awaited", "Quais imagens novas são esperadas?", awaited)
        ];
    }

    // ---------- inventário ----------

    public static async Task<string> CsvAsync(FruviDbContext db, CancellationToken ct)
    {
        var rows = await RowsAsync(db, false, ct);
        var images = await ImageLibrary.LoadAsync(db, ct);
        var csv = new StringBuilder("tipo;codigo;produto;categoria;unidade;situacao;imagem;situacao_imagem;largura;altura;kb;divide_foto;feita_por_ia;cadastro_pct;pendencias\n");
        static string Cell(object? value)
        {
            var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (text.Length > 0 && "=+-@".Contains(text[0])) text = "'" + text; // planilha não roda fórmula
            return text.IndexOfAny([';', '"', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }
        void Line(params object?[] cells) => csv.AppendJoin(';', cells.Select(Cell)).Append('\n');
        static string Ai(bool? v) => v switch { true => "sim", false => "não", _ => "não informado" };
        foreach (var r in rows)
        {
            images.TryGetValue(r.ImageKey, out var i);
            Line("produto", r.Id, r.Name, r.Category, r.Unit, r.StateLabel, r.ImageKey, r.ImageStatus, i?.Width, i?.Height, i is null ? null : i.Bytes / 1024,
                r.SharedImage ? "sim" : "não", Ai(i?.AiGenerated), r.Percent, string.Join(", ", r.Pending.Select(p => p.Label)));
        }
        var used = rows.Select(r => r.ImageKey).ToHashSet();
        foreach (var i in images.Values.Where(i => !used.Contains(i.Key)).OrderBy(i => i.Key))
            Line("imagem sem produto", "", i.Label, "", "", "", i.Key, i.Status, i.Width, i.Height, i.Bytes / 1024, "", Ai(i.AiGenerated), "", "");
        foreach (var a in ImageLibrary.StillAwaited(images.Values))
            Line("imagem esperada", a.ProductIds.FirstOrDefault(), a.Label, "", "", "", "", "não recebida", "", "", "", "", "", "", a.Note);
        return csv.ToString();
    }
}
