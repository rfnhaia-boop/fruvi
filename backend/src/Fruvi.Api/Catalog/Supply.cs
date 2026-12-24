using System.Globalization;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Catalog;

/// <summary>
/// Como a Fruvi consegue o produto e se o fornecedor tem. Não é estoque: sob demanda vende sem contagem
/// e para de vender só quando alguém avisa que está indisponível, limitado ou sob consulta.
/// </summary>
public static class Supply
{
    public const string Available = "available", Consult = "consult", Limited = "limited", Unavailable = "unavailable";
    public static readonly string[] States = [Available, Consult, Limited, Unavailable];
    public const int MaxBatch = 500;

    public static bool Expired(Product p, DateTime now) => p.Availability.Length > 0 && p.AvailableUntilUtc is { } until && until <= now;

    /// <summary>O aviso que vale agora. Vencido volta a disponível; a equipe recebe o lembrete para conferir.</summary>
    public static string StateOf(Product p, DateTime now) => p.Availability.Length == 0 || Expired(p, now) ? Available : p.Availability;

    /// <summary>Não dá para comprar: acabou a contagem própria, o limite do fornecedor ou ele avisou que não tem.</summary>
    public static bool Out(Product p, DateTime now) => StockControl.SoldOut(p) || StateOf(p, now) switch
    {
        Unavailable => true,
        Limited => p.AvailableMilli <= 0,
        _ => false
    };

    // ---------- modo de venda ----------

    public sealed record ModeEffect(string Id, string Name, string Before, string After, string Effect);

    /// <summary>O que muda em cada produto se a loja passar para este modo. Não grava nada.</summary>
    public static async Task<(string Current, List<ModeEffect> Changes, int Total, int Exceptions)> PreviewAsync(FruviDbContext db, string mode, CancellationToken ct)
    {
        var current = await db.AppConfigSettings.AsNoTracking().OrderBy(c => c.Id).Select(c => c.SupplyMode).FirstOrDefaultAsync(ct) ?? "own";
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var after = mode == "on_demand";
        var changes = products.Where(p => p.SupplyMode.Length == 0 && p.OnDemand != after).Select(p => new ModeEffect(p.Id, p.Name, Word(p.OnDemand), Word(after),
            !p.TrackStock ? "Vende igual: já não tinha contagem."
            : after ? p.StockMilli <= 0 ? "Volta a vender: estava escondido porque a contagem zerou." : $"Deixa de respeitar a contagem ({Amount(p.StockMilli, p)}). O número fica guardado."
            : p.StockMilli <= 0 ? "Some da loja: a contagem guardada está em zero." : $"Volta a respeitar a contagem guardada ({Amount(p.StockMilli, p)}).")).ToList();
        return (current, changes, products.Count, products.Count(p => p.SupplyMode.Length > 0));
        static string Word(bool onDemand) => onDemand ? "on_demand" : "own";
    }

    public static string Amount(int milli, Product p) => $"{(milli / 1000m).ToString("0.###", CultureInfo.GetCultureInfo("pt-BR"))} {(p.SaleMode == "kg" ? "kg" : "un")}";

    /// <summary>Muda o modo da loja na mesma fila da criação de pedidos. Contagem, custo e pedidos antigos não mudam.</summary>
    public static Task<int> SetModeAsync(FruviDbContext db, string mode, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.Create, async () =>
        {
            var config = await db.AppConfigSettings.OrderBy(c => c.Id).FirstOrDefaultAsync(ct);
            if (config is null) db.AppConfigSettings.Add(config = new AppConfigSetting());
            else await db.Entry(config).ReloadAsync(ct);
            config.SupplyMode = mode;
            config.UpdatedAtUtc = DateTime.UtcNow;
            db.ChangeReason = mode == "on_demand" ? "loja passou a vender sob demanda" : "loja voltou a respeitar a contagem";
            await db.SaveChangesAsync(ct);
            var onDemand = mode == "on_demand";
            return await db.Products.Where(p => p.SupplyMode == "" && p.OnDemand != onDemand).ExecuteUpdateAsync(s => s.SetProperty(p => p.OnDemand, onDemand), ct);
        }, ct);

    public static Task<string?> SetProductModeAsync(FruviDbContext db, IReadOnlyCollection<string> ids, string mode, string reason, CancellationToken ct) =>
        OrderTransaction.RunAsync<string?>(db, OrderTransaction.Create, async () =>
        {
            var products = await LoadAsync(db, ids, ct);
            if (products.Count != ids.Count) return "Tem produto que não existe mais. Recarregue. Nada foi salvo.";
            foreach (var p in products) { p.SupplyMode = mode; p.UpdatedAtUtc = DateTime.UtcNow; }
            db.ChangeReason = reason;
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    // ---------- disponibilidade ----------

    private static async Task<List<Product>> LoadAsync(FruviDbContext db, IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        foreach (var p in products) await db.Entry(p).ReloadAsync(ct);
        return products;
    }

    public sealed record Notice(string State, decimal? Quantity = null, DateTime? UntilUtc = null, string? Reason = null);

    public static string? Check(Notice n, DateTime now)
    {
        if (!States.Contains(n.State)) return "Escolha uma situação da lista.";
        if (n.State == Limited && n.Quantity is null or < 0 or > 100_000) return "Informe quanto o fornecedor tem.";
        if (n.UntilUtc is { } until && (until <= now || until > now.AddDays(90))) return "A validade precisa ser depois de agora e em até 90 dias.";
        if (n.State != Available && string.IsNullOrWhiteSpace(n.Reason)) return "Escreva o motivo.";
        return null;
    }

    /// <summary>Um produto ou muitos: ou todos mudam, ou nenhum. Pedidos já feitos não são tocados.</summary>
    public static Task<string?> SetAsync(FruviDbContext db, IReadOnlyCollection<string> ids, Notice n, string by, CancellationToken ct) =>
        OrderTransaction.RunAsync<string?>(db, OrderTransaction.Create, async () =>
        {
            var products = await LoadAsync(db, ids, ct);
            if (products.Count != ids.Count) return "Tem produto que não existe mais. Recarregue. Nada foi salvo.";
            var now = DateTime.UtcNow;
            var reason = Redact.Text(n.Reason?.Trim() ?? "");
            foreach (var p in products)
            {
                p.Availability = n.State == Available ? "" : n.State;
                p.AvailableMilli = n.State == Limited ? (int)Math.Round(n.Quantity!.Value * 1000m) : 0;
                p.AvailableUntilUtc = n.State == Available ? null : n.UntilUtc;
                p.AvailabilityNote = reason.Length > 200 ? reason[..200] : reason;
                p.AvailabilityBy = by;
                p.AvailabilityAtUtc = now;
                p.AvailabilitySeq++;
                p.UpdatedAtUtc = now;
            }
            // quem decidiu já conferiu: a pendência desses produtos fecha junto
            foreach (var c in await db.SupplyChecks.Where(c => ids.Contains(c.ProductId) && c.Status == "open").ToListAsync(ct))
                Close(c, n.State == Unavailable ? "unavailable" : "keep", by, now);
            db.ChangeReason = reason.Length > 0 ? reason : "disponível de novo";
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    /// <summary>
    /// Usa a parte limitada, na mesma instrução em que confere se ainda dá. Devolve o produto que não coube.
    /// Chamar dentro da trava de criação, com o estoque próprio já conferido.
    /// </summary>
    public static async Task<Product?> TakeAsync(FruviDbContext db, IReadOnlyDictionary<string, Product> products, IReadOnlyCollection<OrderLineItem> lines, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var line in lines)
        {
            if (!products.TryGetValue(line.ProductId, out var p) || StateOf(p, now) != Limited) continue;
            line.LimitMilli = Portion(p, line.Label) * line.Quantity;
            line.LimitSeq = p.AvailabilitySeq;
        }
        var taken = new List<(string Id, int Seq, int Amount)>();
        foreach (var group in lines.Where(l => l.LimitMilli > 0).GroupBy(l => (l.ProductId, l.LimitSeq)))
        {
            var (id, seq, need) = (group.Key.ProductId, group.Key.LimitSeq, group.Sum(l => l.LimitMilli));
            var rows = await db.Products.Where(p => p.Id == id && p.AvailabilitySeq == seq && p.AvailableMilli >= need)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.AvailableMilli, p => p.AvailableMilli - need), ct);
            if (rows == 0)
            {
                foreach (var t in taken) await GiveBackAsync(db, t.Id, t.Seq, t.Amount, ct);
                foreach (var line in lines) (line.LimitMilli, line.LimitSeq) = (0, 0);
                return await db.Products.AsNoTracking().FirstAsync(p => p.Id == id, ct);
            }
            taken.Add((id, seq, need));
        }
        return null;
    }

    /// <summary>Caixa fechada não tem peso conhecido: com quantidade limitada conta a caixa inteira como tudo que resta, então só passa conferida pela equipe.</summary>
    private static int Portion(Product p, string label) => StockControl.PerPortion(p, label) is > 0 and var milli ? milli : 100_000_000;

    /// <summary>Pedido que caiu devolve só para o mesmo aviso. Se a equipe já informou outro número, ele é que vale.</summary>
    public static async Task ReturnAsync(FruviDbContext db, Order order, CancellationToken ct)
    {
        foreach (var line in order.LineItems.Where(l => l.LimitMilli > 0))
        {
            await GiveBackAsync(db, line.NowProductId, line.LimitSeq, line.LimitMilli, ct);
            (line.LimitMilli, line.LimitSeq) = (0, 0);
        }
    }

    private static Task GiveBackAsync(FruviDbContext db, string id, int seq, int amount, CancellationToken ct) =>
        db.Products.Where(p => p.Id == id && p.AvailabilitySeq == seq && p.Availability == Limited)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.AvailableMilli, p => p.AvailableMilli + amount), ct);

    // ---------- conferência ----------

    private static void Close(SupplyCheck c, string decision, string by, DateTime now) => (c.Status, c.Decision, c.DecidedBy, c.DecidedAtUtc) = ("done", decision, by, now);

    /// <summary>Abre a pendência uma vez só. Quem chama salva.</summary>
    public static async Task OpenCheckAsync(FruviDbContext db, string productId, string kind, int? supplierId, int? listId, string note, CancellationToken ct)
    {
        if (db.SupplyChecks.Local.Any(c => c.ProductId == productId && c.Kind == kind && c.Status == "open")) return;
        if (await db.SupplyChecks.AnyAsync(c => c.ProductId == productId && c.Kind == kind && c.Status == "open", ct)) return;
        db.SupplyChecks.Add(new SupplyCheck { ProductId = productId, Kind = kind, SupplierId = supplierId, PriceListId = listId, Note = Redact.Text(note), CreatedBy = db.Actor });
    }

    /// <summary>
    /// Tabela completa aprovada: o que não veio vira pendência (nunca indisponível sozinho) e o que voltou fecha a pendência antiga.
    /// </summary>
    public static async Task ReviewTableAsync(FruviDbContext db, PriceList list, CancellationToken ct)
    {
        var present = (await db.PriceListLines.Where(l => l.PriceListId == list.Id && l.ProductId != "").Select(l => l.ProductId).ToListAsync(ct)).ToHashSet();
        foreach (var c in await db.SupplyChecks.Where(c => c.Kind == "missing_table" && c.Status == "open" && c.SupplierId == list.SupplierId && present.Contains(c.ProductId)).ToListAsync(ct))
            Close(c, "back", db.Actor, DateTime.UtcNow);
        if (list.Scope != "full") return;
        var known = await db.SupplierItems.Where(i => i.SupplierId == list.SupplierId && !i.Disabled).Select(i => i.ProductId).Distinct().ToListAsync(ct);
        var gone = known.Where(id => !present.Contains(id)).ToList();
        foreach (var p in await db.Products.AsNoTracking().Where(p => gone.Contains(p.Id) && p.Active && p.Availability != Unavailable).ToListAsync(ct))
            await OpenCheckAsync(db, p.Id, "missing_table", list.SupplierId, list.Id, $"Não veio na tabela de {list.TableDate:dd/MM/yyyy}.", ct);
    }

    public static Task<string?> DecideAsync(FruviDbContext db, int id, string decision, string by, CancellationToken ct) =>
        OrderTransaction.RunAsync<string?>(db, OrderTransaction.Create, async () =>
        {
            var check = await db.SupplyChecks.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (check is null) return "Pendência não encontrada.";
            await db.Entry(check).ReloadAsync(ct);
            if (check.Status != "open") return "Outra pessoa já resolveu essa pendência.";
            if (decision == Unavailable)
            {
                // SetAsync fecha a pendência junto, na mesma transação
                return await SetAsync(db, [check.ProductId], new(Unavailable, Reason: check.Note.Length > 0 ? check.Note : "Conferido com o fornecedor."), by, ct);
            }
            Close(check, "keep", by, DateTime.UtcNow);
            db.ChangeReason = "conferido: continua à venda";
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    // ---------- leitura da equipe ----------

    public static async Task<object> PanelAsync(FruviDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var mode = await db.AppConfigSettings.AsNoTracking().OrderBy(c => c.Id).Select(c => c.SupplyMode).FirstOrDefaultAsync(ct) ?? "own";
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var names = products.ToDictionary(p => p.Id);
        var checks = await db.SupplyChecks.AsNoTracking().Where(c => c.Status == "open").OrderByDescending(c => c.Id).ToListAsync(ct);
        return new
        {
            mode,
            products = products.Select(p => new
            {
                p.Id, p.Name, p.Unit, p.SaleMode, p.ImgKey, p.CustomImageUrl, p.Category, p.Active, exception = p.SupplyMode, p.OnDemand,
                state = StateOf(p, now), left = StateOf(p, now) == Limited ? p.AvailableMilli / 1000m : (decimal?)null,
                until = StateOf(p, now) == Available ? null : Utc(p.AvailableUntilUtc), note = StateOf(p, now) == Available ? "" : p.AvailabilityNote,
                by = p.AvailabilityBy, at = Utc(p.AvailabilityAtUtc), counted = p.TrackStock ? p.StockMilli / 1000m : (decimal?)null, inStore = p.Active && !Out(p, now)
            }),
            checks = checks.Where(c => names.ContainsKey(c.ProductId)).Select(c => new { c.Id, c.ProductId, name = names[c.ProductId].Name, c.Kind, c.Note, at = Utc(c.CreatedAtUtc), by = c.CreatedBy })
                .Concat(products.Where(p => Expired(p, now)).Select(p => new { Id = 0, ProductId = p.Id, name = p.Name, Kind = "expired", Note = p.AvailabilityNote, at = Utc(p.AvailableUntilUtc!.Value), by = p.AvailabilityBy }))
        };
    }

    private static DateTime? Utc(DateTime? d) => d is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;

    private static readonly string[] HistoryFields = ["SupplyMode=", "Availability=", "AvailableMilli=", "AvailableUntilUtc="];

    /// <summary>Cada mudança de disponibilidade ou de modo, com autor e motivo, direto da trilha que ninguém apaga.</summary>
    public static async Task<object> HistoryAsync(FruviDbContext db, string productId, CancellationToken ct)
    {
        var entries = await db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Product" && a.EntityId == productId && (a.After.Contains("Availab") || a.After.Contains("SupplyMode")))
            .OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
        return entries.Select(a => new { at = Utc(a.AtUtc), by = a.ActorName, a.Reason, before = Parts(a.Before), after = Parts(a.After) });
        static Dictionary<string, string> Parts(string text) => text.Split("; ").Where(t => HistoryFields.Any(t.StartsWith))
            .Select(t => t.Split('=', 2)).GroupBy(t => t[0]).ToDictionary(g => char.ToLowerInvariant(g.Key[0]) + g.Key[1..], g => g.First()[1]);
    }
}
