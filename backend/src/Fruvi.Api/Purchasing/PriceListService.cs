using System.Security.Cryptography;
using System.Text;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Purchasing;

/// <summary>Tabelas de fornecedor: associar, comparar, aprovar e desfazer. Aprovar muda CUSTO, nunca o preço de venda.</summary>
public static class PriceListService
{
    private const string Lock = "purchasing";
    public const decimal SuspiciousPct = 40m, SuspiciousPrice = 500m;

    public sealed class Conflict(string message) : Exception(message);
    public sealed class Invalid(string message) : Exception(message);

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    public static async Task<CommercialPolicy> PolicyAsync(FruviDbContext db, CancellationToken ct) =>
        await db.CommercialPolicies.AsNoTracking().FirstOrDefaultAsync(ct) ?? new CommercialPolicy();

    /// <summary>Condição que vale na data: a do período, senão a do cadastro.</summary>
    public static async Task<(decimal Discount, decimal? MinOrder, decimal? Delivery, decimal? Separation, string Terms)> TermsAsync(FruviDbContext db, Supplier s, DateOnly date, CancellationToken ct)
    {
        var term = await db.SupplierTerms.AsNoTracking()
            .Where(t => t.SupplierId == s.Id && t.ValidFrom <= date && (t.ValidTo == null || t.ValidTo >= date))
            .OrderByDescending(t => t.ValidFrom).ThenByDescending(t => t.Id).FirstOrDefaultAsync(ct);
        return term is null
            ? (s.DefaultDiscountPct, s.MinOrder, s.DeliveryCost, s.SeparationCost, s.PaymentTerms)
            : (term.DiscountPct, term.MinOrder ?? s.MinOrder, term.DeliveryCost ?? s.DeliveryCost, term.SeparationCost ?? s.SeparationCost,
               term.PaymentTerms.Length > 0 ? term.PaymentTerms : s.PaymentTerms);
    }

    // ---------- entrada ----------

    public sealed record Header(int SupplierId, DateOnly? TableDate, DateOnly? ValidUntil, string? Scope, string? Note);

    public static async Task<PriceList> CreateAsync(FruviDbContext db, Header header, string source, string fileName, byte[] content, string contentType,
        IReadOnlyList<ReadLine> lines, string readNote, CancellationToken ct)
    {
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == header.SupplierId, ct) ?? throw new Invalid("Escolha o fornecedor.");
        if (!supplier.Active) throw new Invalid("Fornecedor desativado.");
        var date = header.TableDate ?? Today;
        if (date > Today.AddDays(30) || date < Today.AddYears(-2)) throw new Invalid("Confira a data da tabela.");
        if (header.ValidUntil is { } until && until < date) throw new Invalid("A vigência termina antes da data da tabela.");
        var scope = header.Scope == "full" ? "full" : "partial";
        // o mesmo texto colado com outro fim de linha continua sendo o mesmo arquivo
        var hash = System.Convert.ToHexString(SHA256.HashData(source == "text" || source == "manual"
            ? Encoding.UTF8.GetBytes(string.Join('\n', Encoding.UTF8.GetString(content).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)))
            : content));

        var list = await OrderTransaction.RunAsync(db, Lock, async () =>
        {
            var same = await db.PriceLists.AsNoTracking().Where(l => l.SupplierId == supplier.Id && l.Hash == hash && l.Status != "cancelled").OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
            if (same is not null && same.TableDate == date)
                throw new Conflict($"Essa tabela já foi recebida (nº {same.Id}, de {same.TableDate:dd/MM}). Abra a que já existe.");
            // preço repetido na semana seguinte é normal; arquivo antigo reenviado por engano também acontece: avisa
            var note = same is null ? readNote : OrderText($"Atenção: conteúdo idêntico ao da tabela nº {same.Id}, de {same.TableDate:dd/MM}. Confira se é mesmo a nova. {readNote}", 300);
            var created = new PriceList
            {
                SupplierId = supplier.Id, TableDate = date, ValidUntil = header.ValidUntil, Scope = scope, Source = source,
                FileName = OrderText(fileName, 120), Hash = hash, Note = OrderText(header.Note, 300), ReadNote = note, CreatedBy = db.Actor
            };
            db.PriceLists.Add(created);
            await db.SaveChangesAsync(ct);
            if (content.Length > 0) db.PriceListFiles.Add(new PriceListFile { PriceListId = created.Id, Content = content, ContentType = contentType });

            var catalog = await db.Products.AsNoTracking().ToListAsync(ct);
            var links = await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == supplier.Id).ToListAsync(ct);
            var number = 0;
            foreach (var read in lines.Take(TableText.MaxLines))
            {
                var line = ToLine(read, created.Id, ++number);
                Associate(line, catalog, links);
                db.PriceListLines.Add(line);
            }
            await db.SaveChangesAsync(ct);
            return created;
        }, ct);
        return list;
    }

    private static string OrderText(string? value, int max) => (value ?? "").Trim() is var v && v.Length > max ? v[..max] : v;

    public static PriceListLine ToLine(ReadLine read, int listId, int number) => new()
    {
        PriceListId = listId, Number = number, RawText = OrderText(read.Raw, 300), Code = OrderText(read.Code, 40),
        Name = OrderText(read.Name, 120), Variety = OrderText(read.Variety, 60), Grade = OrderText(read.Grade, 60), Unit = read.Unit,
        Price = read.Price, Content = read.Content, ContentUnit = read.ContentUnit, BoxPrice = read.BoxPrice, BoxContent = read.BoxContent,
        DiscountPct = read.Discount is >= 0 and <= 100 ? read.Discount : null, Doubt = OrderText(read.Doubt, 80), Confidence = read.Confidence, Box = read.Box
    };

    private static string KeyOf(PriceListLine l) => TableText.LinkKey($"{l.Name} {l.Variety} {l.Grade}", l.Unit, l.Content, l.ContentUnit);

    /// <summary>Só liga sozinho o que já foi confirmado antes ou tem o mesmo nome. Semelhança só vira sugestão.</summary>
    public static void Associate(PriceListLine line, IReadOnlyList<Product> catalog, IReadOnlyList<SupplierItem> links)
    {
        var key = KeyOf(line);
        var name = TableText.NameKey($"{line.Name} {line.Variety} {line.Grade}");
        links = links.Where(i => !i.Disabled && catalog.Any(p => p.Id == i.ProductId)).ToList();
        var byCode = line.Code.Length > 0 ? links.FirstOrDefault(i => i.Code == line.Code) : null;
        // o mesmo código com outro nome pode ser código reaproveitado: pergunta
        if (byCode is not null && NameOf(byCode) != name) { line.Match = "changed"; return; }
        var link = byCode ?? links.FirstOrDefault(i => i.Key == key);
        // veio "caixa" sem dizer o tamanho: vale o já confirmado, se só existir um
        if (link is null && line.Content is null && line.Unit is not ("" or "kg" or "un" or "g")
            && links.Where(i => i.Key.StartsWith(key, StringComparison.Ordinal)).ToList() is [var only]) link = only;
        var similar = false;
        if (link is null && line.Confidence is not null && Misread(line, name, links) is { } meant) (link, similar) = (meant, true);
        if (link is not null)
        {
            // era por quilo e veio por unidade (ou o contrário, ou outra embalagem): o vínculo antigo não serve sem alguém olhar
            if (!SameSale(link, line)) { line.Match = "changed"; return; }
            (line.ProductId, line.Match) = (link.ProductId, similar ? "similar" : "confirmed");
            if (line.Content is null && link.Content is not null) (line.Content, line.ContentUnit) = (link.Content, link.ContentUnit);
            if (link.FactorManual) line.Factor = link.Factor;
            // a caixa de sempre: só reaproveita o conteúdo se o preço dela ainda combina com o avulso; se não, a caixa pode ter mudado de tamanho
            if (line.BoxPrice is > 0 && line.BoxContent is null && link.BoxContent is { } inside
                && (inside == 0 || line.Price is not > 0 || line.BoxPrice / inside / line.Price is >= 0.5m and <= 1.3m)) line.BoxContent = inside;
            return;
        }
        // nome já conhecido, só que em outra embalagem: não é produto novo, mas também não liga sozinho
        if (links.Any(i => NameOf(i) == name)) { line.Match = "changed"; return; }
        var withPackage = line.Unit is "" or "kg" or "un" or "g" || line.Content is null ? null
            : TableText.NameKey($"{line.Name} {line.Variety} {line.Grade} {line.Unit} {line.Content:0.###} {line.ContentUnit}");
        var exact = catalog.Where(p => withPackage is not null && TableText.NameKey(p.Name) == withPackage).ToList();
        if (exact.Count == 0) exact = catalog.Where(p => TableText.NameKey(p.Name) == name).ToList();
        if (exact.Count == 1) { (line.ProductId, line.Match) = (exact[0].Id, "exact"); return; }
        line.Match = Suggest(line, catalog).Count > 0 ? "suggested" : "none";
    }

    private static string NameOf(SupplierItem i) => i.Key.Split('|')[0];

    private static bool SameSale(SupplierItem link, PriceListLine line) => line.Unit.Length == 0 || link.Unit.Length == 0 || link.Unit == line.Unit
        || link.Unit is not ("kg" or "un" or "g") && line.Unit == link.Unit;

    /// <summary>
    /// Nome lido na foto com uma letra trocada ("COUVE MANTEIQA"). Só vale quando sobra um único nome aprendido possível, a palavra lida não existe
    /// em nenhum outro nome, os números são iguais e a diferença não é de calibre nem de classificação.
    /// </summary>
    private static SupplierItem? Misread(PriceListLine line, string name, IReadOnlyList<SupplierItem> links)
    {
        if (name.Length < 5) return null;
        // só letras que a foto confunde ("UMAO M" é LIMAO M), e um único nome possível
        var twins = links.Where(i => TableText.LookAlike(NameOf(i)) == TableText.LookAlike(name)).ToList();
        if (twins.Select(NameOf).Distinct().Count() == 1) return twins.FirstOrDefault(i => SameSale(i, line) && i.Key.Split('|')[2] == KeyOf(line).Split('|')[2]);
        var close = links.Where(i => TableText.Distance(NameOf(i), name) <= 2).ToList();
        if (close.Select(NameOf).Distinct().Count() != 1) return null;
        var link = close.FirstOrDefault(i => SameSale(i, line) && i.Key.Split('|')[2] == KeyOf(line).Split('|')[2]);
        if (link is null || TableText.Distance(NameOf(link), name) > (name.Length >= 12 ? 2 : 1)) return null;
        string[] read = name.Split(' '), known = NameOf(link).Split(' ');
        var vocabulary = links.SelectMany(i => NameOf(i).Split(' ')).ToHashSet();
        if (read.Length != known.Length) return string.Concat(read) == string.Concat(known) ? link : null; // espaço perdido ou sobrando
        var differ = read.Zip(known).Where(p => p.First != p.Second).ToList();
        return differ.All(p => p.Second.Length >= 4 && !vocabulary.Contains(p.First) && !p.First.Any(char.IsDigit) && !p.Second.Any(char.IsDigit)) ? link : null;
    }

    /// <summary>Parecidos para a pessoa escolher; o produto que já era deste nome vem primeiro.</summary>
    public static List<Product> Suggest(PriceListLine line, IReadOnlyList<Product> catalog, IReadOnlyList<SupplierItem> links)
    {
        var name = TableText.NameKey($"{line.Name} {line.Variety} {line.Grade}");
        var before = links.Where(i => NameOf(i) == name || line.Code.Length > 0 && i.Code == line.Code).Select(i => i.ProductId).Distinct().ToList();
        return catalog.Where(p => before.Contains(p.Id)).Concat(Suggest(line, catalog)).DistinctBy(p => p.Id).Take(4).ToList();
    }

    public static List<Product> Suggest(PriceListLine line, IReadOnlyList<Product> catalog)
    {
        var words = TableText.NameKey($"{line.Name} {line.Variety} {line.Grade}").Split(' ').ToHashSet();
        return catalog.Select(p =>
        {
            var other = TableText.NameKey(p.Name).Split(' ').ToHashSet();
            // "mantega" e "manteiga", "italia" e "italiana" contam quase como a mesma palavra
            var same = words.Sum(w => other.Contains(w) ? 1.0 : w.Length >= 5 && other.Any(o => o.Length >= 5 && (TableText.Distance(o, w) <= 2 && o[0] == w[0] || o.StartsWith(w) || w.StartsWith(o))) ? 0.8 : 0);
            return (p, score: same / Math.Max(1, words.Count + other.Count - same));
        }).Where(x => x.score >= 0.3).OrderByDescending(x => x.score).ThenBy(x => x.p.Name).Take(3).Select(x => x.p).ToList();
    }

    // ---------- comparação ----------

    public sealed record Row(
        PriceListLine Line, Product? Product, decimal DiscountPct,
        decimal? ListPrice, decimal? NetCost, decimal? BoxNet, decimal? BoxContent,
        decimal? PreviousList, decimal? PreviousCost, decimal? VariationPct, string Direction,
        decimal? CurrentPrice, decimal? SuggestedPrice, decimal? MarginPct, string[] Flags, bool Approvable, bool AutoSelect, string Reason);

    private static readonly string[] Blocking = ["new", "uncertain", "duplicate", "box_without_content", "unit_mismatch", "no_price", "stale", "misread", "changed"];

    public static async Task<List<Row>> EvaluateAsync(FruviDbContext db, PriceList list, CancellationToken ct)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == list.SupplierId, ct);
        var terms = await TermsAsync(db, supplier, list.TableDate, ct);
        var policy = await PolicyAsync(db, ct);
        var lines = await db.PriceListLines.AsNoTracking().Where(l => l.PriceListId == list.Id).OrderBy(l => l.Number).ToListAsync(ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var links = await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == list.SupplierId).ToListAsync(ct);
        var history = await db.ProductCostHistory.AsNoTracking().Where(h => h.SupplierId == list.SupplierId && (h.Kind == "approved" || h.Kind == "revert")).ToListAsync(ct);
        // o que vale como "anterior" é a última tabela aprovada deste fornecedor, sem contar esta
        var previous = history.Where(h => h.PriceListId != list.Id).GroupBy(h => h.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.Id).First());
        var live = lines.Where(l => l.Status is "pending" or "approved" or "review").ToList();
        var repeated = live.Where(l => l.ProductId.Length > 0).GroupBy(l => l.ProductId).Where(g => g.Count() > 1).SelectMany(g => g)
            .Concat(live.GroupBy(KeyOf).Where(g => g.Count() > 1).SelectMany(g => g)).Select(l => l.Id).ToHashSet();

        var catalog = products.Values.ToList();
        var rows = new List<Row>();
        foreach (var line in lines)
        {
            var product = line.ProductId.Length > 0 ? products.GetValueOrDefault(line.ProductId) : null;
            var flags = new List<string>();
            var discount = line.DiscountPct ?? links.FirstOrDefault(i => i.ProductId == line.ProductId && i.DiscountPct != null)?.DiscountPct ?? terms.Discount;
            decimal? listPrice = null, net = null, boxNet = null, boxContent = null;
            if (line.Price is not > 0 && line.BoxPrice is not > 0) flags.Add("no_price");
            if (line.Doubt.Length > 0) flags.Add("misread");
            if (product is null) flags.Add(line.Match switch { "suggested" => "uncertain", "changed" => "changed", _ => "new" });
            else
            {
                var package = TableText.ProductPackaging(product.Unit, product.SaleMode);
                if (line.Price is > 0)
                {
                    var converted = line.Factor is > 0 and var factor ? new(PurchasingMath.R4(line.Price.Value / factor), "")
                        : TableText.Convert(line.Price.Value, line.Unit, line.Content, line.ContentUnit, package);
                    listPrice = converted.Price;
                    if (converted.Problem.Length > 0) flags.Add(converted.Problem);
                }
                if (line.BoxPrice is > 0)
                {
                    if (line.BoxContent is > 0 && package.Unit is "kg" or "un")
                    {
                        (boxNet, boxContent) = (PurchasingMath.Net(line.BoxPrice.Value, discount), line.BoxContent);
                        // só veio o preço da caixa: o custo por unidade sai dela
                        if (line.Price is not > 0) listPrice = PurchasingMath.R4(line.BoxPrice.Value / line.BoxContent.Value);
                    }
                    else if (line.BoxContent != 0) flags.Add("box_without_content");
                    else if (line.Price is not > 0) flags.Add("no_price");
                }
                else if (line.Unit == "caixa" && line.Content is > 0 && line.Price is > 0)
                    (boxNet, boxContent) = (PurchasingMath.Net(line.Price.Value, discount), line.Content);
                if (PlainIndustrial(line.Name) && package.Unit == "maco" && line.Factor is null) flags.Add("unit_mismatch");
                if (listPrice is { } value) net = PurchasingMath.Net(value, discount);
            }

            var before = product is null ? null : previous.GetValueOrDefault(product.Id);
            var previousCost = line.Status == "approved" ? line.PreviousCost : product?.Cost;
            decimal? variation = before?.ListPrice is > 0 && listPrice is { } a ? PurchasingMath.R2((a - before.ListPrice.Value) / before.ListPrice.Value * 100m)
                : previousCost is > 0 && net is { } b ? PurchasingMath.R2((b - previousCost.Value) / previousCost.Value * 100m) : null;
            var direction = variation is null ? (product is null ? "new" : "first") : Math.Abs(variation.Value) < 0.005m ? "same" : variation > 0 ? "up" : "down";
            if (variation is { } v && Math.Abs(v) > SuspiciousPct || listPrice > SuspiciousPrice) flags.Add("suspicious");
            // aumento acima do limite da política só entra se alguém marcar
            var overLimit = policy.CostIncreaseLimitPct is { } limit && direction == "up" && variation > limit;
            if (overLimit) flags.Add("over_limit");
            if (repeated.Contains(line.Id)) flags.Add("duplicate");
            if (line.Status is "pending" or "review" && product is not null && before is not null && before.Date > list.TableDate) flags.Add("stale");

            var approvable = line.Status is "pending" or "review" && product is not null && net is > 0 && !flags.Any(Blocking.Contains);
            rows.Add(new Row(line, product, discount, listPrice, net, boxNet, boxContent, before?.ListPrice, previousCost, variation, direction,
                product?.Price, listPrice is { } lp ? PurchasingMath.SuggestedSale(lp, policy.SurchargeOnListPct) : null,
                net is { } n && product?.Price > 0 ? PurchasingMath.Profit(product.Price, n, policy).MarginPct : null,
                [.. flags.Distinct()], approvable, approvable && !flags.Contains("suspicious") && !overLimit && line.Status == "pending",
                line.Status is "pending" or "review" ? PendingReason.Of(line, product, flags, catalog, links) : ""));
        }
        return rows;
    }

    private static bool PlainIndustrial(string name) => TableText.NameKey(name).Contains("industrial", StringComparison.Ordinal);

    /// <summary>Numa tabela completa, o que este fornecedor já cotou e agora não veio. Nada é desativado.</summary>
    public static async Task<List<object>> MissingAsync(FruviDbContext db, PriceList list, CancellationToken ct)
    {
        if (list.Scope != "full") return [];
        var present = await db.PriceListLines.Where(l => l.PriceListId == list.Id && l.ProductId != "").Select(l => l.ProductId).ToListAsync(ct);
        var known = await db.SupplierItems.Where(i => i.SupplierId == list.SupplierId).Select(i => i.ProductId).Distinct().ToListAsync(ct);
        var gone = known.Except(present).ToList();
        return (await db.Products.AsNoTracking().Where(p => gone.Contains(p.Id)).OrderBy(p => p.Name).ToListAsync(ct))
            .Select(p => (object)new { p.Id, p.Name, p.Cost }).ToList();
    }

    // ---------- decisões ----------

    private static async Task<PriceList> EditableAsync(FruviDbContext db, int listId, int version, CancellationToken ct)
    {
        var list = await db.PriceLists.FirstOrDefaultAsync(l => l.Id == listId, ct) ?? throw new Invalid("Tabela não encontrada.");
        await db.Entry(list).ReloadAsync(ct);
        if (list.Status == "cancelled") throw new Invalid("Essa tabela foi cancelada.");
        if (list.Version != version) throw new Conflict("Essa tabela mudou enquanto você olhava (outra pessoa, ou outra aba). Recarregue e confira.");
        return list;
    }

    public sealed record LineChange(int Version, string? ProductId, decimal? Price, string? Unit, decimal? Content, string? ContentUnit,
        decimal? BoxPrice, decimal? BoxContent, decimal? DiscountPct, string? Status, bool KeepDiscount = false, bool NoBox = false,
        string? Name = null, decimal? Factor = null, bool SkipBox = false);

    private static string WithoutDoubt(string doubt, string field) => string.Join(';', doubt.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(d => !d.StartsWith(field + ":", StringComparison.Ordinal)));

    public static Task<int> ChangeLineAsync(FruviDbContext db, int listId, int lineId, LineChange change, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, Lock, async () =>
        {
            var list = await EditableAsync(db, listId, change.Version, ct);
            var line = await db.PriceListLines.FirstOrDefaultAsync(l => l.Id == lineId && l.PriceListId == listId, ct) ?? throw new Invalid("Linha não encontrada.");
            await db.Entry(line).ReloadAsync(ct);
            if (line.Status == "approved") throw new Invalid("Linha já aprovada. Para corrigir, desfaça a aprovação.");
            foreach (var value in new[] { change.Price, change.Content, change.BoxPrice, change.BoxContent, change.Factor })
                if (value is <= 0 or >= 1_000_000) throw new Invalid("Use valores maiores que zero.");
            if (change.DiscountPct is < 0 or > 100) throw new Invalid("Desconto entre 0 e 100.");

            if (change.Price is { } price) (line.Price, line.Doubt) = (price, WithoutDoubt(line.Doubt, "price"));
            if (change.Unit is { } unit) line.Unit = TableText.Unit(unit) is { Length: > 0 } u ? u : throw new Invalid("Unidade desconhecida.");
            if (change.Content is { } content) (line.Content, line.ContentUnit) = (content, TableText.Unit(change.ContentUnit) is "un" ? "un" : TableText.Unit(change.ContentUnit) is "g" ? "g" : "kg");
            if (change.BoxPrice is { } boxPrice) (line.BoxPrice, line.Doubt) = (boxPrice, WithoutDoubt(line.Doubt, "boxPrice"));
            // "não tem preço de caixa": a pessoa olhou e a célula está vazia
            if (change.NoBox) (line.BoxPrice, line.Doubt) = (null, WithoutDoubt(line.Doubt, "boxPrice"));
            if (change.BoxContent is { } boxContent) line.BoxContent = boxContent;
            if (change.SkipBox) line.BoxContent = 0;
            if (change.Factor is { } factor) line.Factor = factor;
            // nome lido errado na foto: a pessoa escreve o certo e é o certo que fica aprendido
            if (OrderText(change.Name, 120) is { Length: > 0 } name) (line.Name, line.Confidence) = (name, null);
            if (change.DiscountPct is { } discount) line.DiscountPct = discount;
            var confirm = change.Content is not null || change.BoxContent is not null || change.SkipBox || change.Factor is not null || change.Name is not null;
            // linha vendida em caixa: "vem na caixa" já é o conteúdo
            if (line.Unit == "caixa" && change.Content is null && change.BoxContent is { } inside)
                (line.Content, line.ContentUnit, confirm) = (inside, TableText.Unit(change.ContentUnit) == "un" ? "un" : "kg", line.ProductId.Length > 0);
            if (change.ProductId is not null)
            {
                if (change.ProductId.Length == 0) (line.ProductId, line.Match) = ("", "none");
                else
                {
                    if (!await db.Products.AnyAsync(p => p.Id == change.ProductId, ct)) throw new Invalid("Produto não encontrado.");
                    (line.ProductId, line.Match, confirm) = (change.ProductId, "manual", true);
                }
            }
            // com o nome certo, talvez já seja um conhecido
            if (change.Name is not null && line.ProductId.Length == 0)
                Associate(line, await db.Products.AsNoTracking().ToListAsync(ct), await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == list.SupplierId).ToListAsync(ct));
            if (change.Status is { } status)
                line.Status = status is "pending" or "ignored" or "kept" or "review" ? status : throw new Invalid("Situação inválida.");
            // o que a pessoa confirmou fica aprendido para a próxima tabela
            var keep = change.KeepDiscount && change.DiscountPct is not null;
            if ((confirm || keep) && line.ProductId.Length > 0) await LearnAsync(db, list.SupplierId, line, ct, keep);
            list.Version++;
            await db.SaveChangesAsync(ct);
            return list.Version;
        }, ct);

    /// <summary>"Não compramos por caixa" para várias linhas de uma vez; fica lembrado em cada nome.</summary>
    public static Task<int> SkipBoxAsync(FruviDbContext db, int listId, int version, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, Lock, async () =>
        {
            var list = await EditableAsync(db, listId, version, ct);
            var ids = (await EvaluateAsync(db, list, ct)).Where(r => r.Line.Status is "pending" or "review" && r.Line.Price > 0 && r.Flags.Contains("box_without_content")).Select(r => r.Line.Id).ToList();
            if (ids.Count == 0) throw new Invalid("Nenhuma linha esperando o tamanho da caixa.");
            foreach (var line in await db.PriceListLines.Where(l => ids.Contains(l.Id)).ToListAsync(ct))
            {
                line.BoxContent = 0;
                await LearnAsync(db, list.SupplierId, line, ct);
            }
            list.Version++;
            await db.SaveChangesAsync(ct);
            return list.Version;
        }, ct);

    public const int LearnConfidence = 60;

    private static async Task LearnAsync(FruviDbContext db, int supplierId, PriceListLine line, CancellationToken ct, bool keepDiscount = false)
    {
        // leitura borrada não vira nome aprendido: ou já era um nome conhecido, ou a pessoa precisa escrever o certo
        if (line.Match == "similar" || line.Confidence is < LearnConfidence) return;
        var key = KeyOf(line);
        var link = db.SupplierItems.Local.FirstOrDefault(i => i.SupplierId == supplierId && i.Key == key)
            ?? await db.SupplierItems.FirstOrDefaultAsync(i => i.SupplierId == supplierId && i.Key == key, ct);
        var known = link is not null;
        if (link is null) db.SupplierItems.Add(link = new SupplierItem { SupplierId = supplierId, Key = key });
        link.LastSeenAtUtc = DateTime.UtcNow;
        var product = await db.Products.AsNoTracking().FirstAsync(p => p.Id == line.ProductId, ct);
        var factor = line.Factor ?? Factor(line, product);
        var manual = line.Factor is not null;
        var box = line.BoxContent ?? link.BoxContent;
        var parts = TableText.Parts($"{line.Name} {line.Grade}");
        if (keepDiscount) link.DiscountPct = line.DiscountPct;
        // aprovar de novo o que já se sabia não é outra confirmação
        if (known && !link.Disabled && (link.ProductId, link.Unit, link.Content, link.ContentUnit, link.BoxContent, link.FactorManual) == (line.ProductId, line.Unit, line.Content, line.ContentUnit, box, manual)
            && (!manual || link.Factor == factor) && link.OriginalName.Length > 0) return;
        if (known) link.Version++;
        (link.Disabled, link.Factor, link.FactorManual, link.BoxContent, link.OriginalName) = (false, factor, manual, box, line.Name);
        (link.Variety, link.Grade, link.Size) = (line.Variety.Length > 0 ? line.Variety : parts.Variety, parts.Grade, parts.Size);
        link.ProductId = line.ProductId;
        link.Code = line.Code;
        link.Label = line.Name;
        link.Unit = line.Unit;
        link.Content = line.Content;
        link.ContentUnit = line.ContentUnit;
        link.ConfirmedBy = db.Actor;
        link.ConfirmedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Quantas unidades de venda saem de uma unidade de compra, pela mesma conta que converte o preço.</summary>
    public static decimal? Factor(PriceListLine line, Product product) =>
        TableText.Convert(1000m, line.Unit, line.Content, line.ContentUnit, TableText.ProductPackaging(product.Unit, product.SaleMode)).Price is > 0 and var one ? PurchasingMath.R4(1000m / one) : null;

    public sealed record Approval(int Applied, int Version, string Status, bool AlreadyDone);

    /// <summary>Aplica o conjunto escolhido inteiro ou nada. Repetir a mesma aprovação não aplica de novo.</summary>
    public static Task<Approval> ApproveAsync(FruviDbContext db, int listId, int version, IReadOnlyCollection<int>? lineIds, string reason, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, Lock, async () =>
        {
            if (lineIds is { Count: > 0 })
            {
                var done = await db.PriceListLines.AsNoTracking().CountAsync(l => l.PriceListId == listId && lineIds.Contains(l.Id) && l.Status == "approved", ct);
                if (done == lineIds.Count)
                {
                    var current = await db.PriceLists.AsNoTracking().FirstAsync(l => l.Id == listId, ct);
                    return new Approval(0, current.Version, current.Status, true);
                }
            }
            var list = await EditableAsync(db, listId, version, ct);
            var rows = await EvaluateAsync(db, list, ct);
            var chosen = lineIds is { Count: > 0 }
                ? rows.Where(r => lineIds.Contains(r.Line.Id) && r.Line.Status != "approved").ToList()
                : rows.Where(r => r.AutoSelect).ToList();
            if (chosen.Count == 0) throw new Invalid("Nenhuma linha válida para aprovar.");
            var bad = chosen.Where(r => !r.Approvable).ToList();
            if (bad.Count > 0 || lineIds is { Count: > 0 } && chosen.Count + rows.Count(r => lineIds.Contains(r.Line.Id) && r.Line.Status == "approved") != lineIds.Count)
                throw new Invalid($"Nada foi aplicado: há linha que não pode ser aprovada ({string.Join(", ", bad.Select(r => r.Line.Name).Take(5))}).");

            var supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == list.SupplierId, ct);
            var ids = chosen.Select(r => r.Line.Id).ToList();
            var lines = await db.PriceListLines.Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            db.ChangeReason = reason;
            foreach (var row in chosen)
            {
                var line = lines[row.Line.Id];
                var product = await db.Products.FirstOrDefaultAsync(p => p.Id == line.ProductId, ct) ?? throw new Invalid("Nada foi aplicado: um produto da lista não existe mais.");
                await db.Entry(product).ReloadAsync(ct);
                (line.PreviousCost, line.PreviousBoxCost, line.PreviousSupplier) = (product.Cost, product.BoxCost, product.Supplier);
                product.Cost = row.NetCost!.Value;
                if (row.BoxNet is { } box) product.BoxCost = PurchasingMath.R2(box);
                product.Supplier = supplier.Name;
                product.UpdatedAtUtc = DateTime.UtcNow;
                line.Status = "approved";
                line.AppliedCost = row.NetCost;
                line.AppliedAtUtc = DateTime.UtcNow;
                db.ProductCostHistory.Add(new ProductCostHistory
                {
                    ProductId = product.Id, SupplierId = supplier.Id, Kind = "approved", ListPrice = row.ListPrice, DiscountPct = row.DiscountPct,
                    Cost = row.NetCost.Value, PriceListId = list.Id, Date = list.TableDate, By = db.Actor, Reason = db.ChangeReason
                });
                await LearnAsync(db, supplier.Id, line, ct);
            }
            list.Status = rows.Any(r => !ids.Contains(r.Line.Id) && r.Line.Status is "pending" or "review") ? "partial" : "approved";
            list.Version++;
            list.DecidedBy = db.Actor;
            list.DecidedAtUtc = DateTime.UtcNow;
            await Catalog.Supply.ReviewTableAsync(db, list, ct); // o que não veio na tabela completa vira pendência, nunca some sozinho
            db.CostHistoryHandled = true;
            try { await db.SaveChangesAsync(ct); }
            finally { db.CostHistoryHandled = false; }
            return new Approval(chosen.Count, list.Version, list.Status, false);
        }, ct);

    public static Task CancelAsync(FruviDbContext db, int listId, int version, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, Lock, async () =>
        {
            var list = await EditableAsync(db, listId, version, ct);
            if (await db.PriceListLines.AnyAsync(l => l.PriceListId == listId && l.Status == "approved", ct))
                throw new Invalid("Essa tabela já mudou custos. Desfaça a aprovação antes de cancelar.");
            (list.Status, list.DecidedBy, list.DecidedAtUtc) = ("cancelled", db.Actor, DateTime.UtcNow);
            list.Version++;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>Volta o custo anterior como uma NOVA versão no histórico. Quem mudou depois não é sobrescrito.</summary>
    public static Task<(int Reverted, List<string> Skipped, int Version)> RevertAsync(FruviDbContext db, int listId, int version, string reason, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, Lock, async () =>
        {
            var list = await EditableAsync(db, listId, version, ct);
            var lines = await db.PriceListLines.Where(l => l.PriceListId == listId && l.Status == "approved").ToListAsync(ct);
            if (lines.Count == 0) throw new Invalid("Nada aprovado nesta tabela.");
            db.ChangeReason = reason;
            var skipped = new List<string>();
            var reverted = 0;
            foreach (var line in lines)
            {
                var product = await db.Products.FirstOrDefaultAsync(p => p.Id == line.ProductId, ct);
                if (product is not null) await db.Entry(product).ReloadAsync(ct);
                if (product is null || PurchasingMath.R4(product.Cost) != PurchasingMath.R4(line.AppliedCost ?? 0)) { skipped.Add(line.Name); continue; }
                (product.Cost, product.BoxCost, product.Supplier) = (line.PreviousCost ?? 0, line.PreviousBoxCost, line.PreviousSupplier);
                product.UpdatedAtUtc = DateTime.UtcNow;
                line.Status = "pending";
                db.ProductCostHistory.Add(new ProductCostHistory
                {
                    ProductId = product.Id, SupplierId = list.SupplierId, Kind = "revert", Cost = product.Cost, PriceListId = list.Id,
                    Date = Today, By = db.Actor, Reason = db.ChangeReason
                });
                reverted++;
            }
            list.Status = reverted == lines.Count ? "draft" : "partial";
            list.Version++;
            db.CostHistoryHandled = true;
            try { await db.SaveChangesAsync(ct); }
            finally { db.CostHistoryHandled = false; }
            return (reverted, skipped, list.Version);
        }, ct);
}
