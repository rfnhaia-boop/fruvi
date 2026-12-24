using System.Globalization;
using System.Text;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Catalog;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Suppliers;

/// <summary>
/// O que precisa vir do fornecedor em cada dia, somado sozinho a partir dos pedidos. Não guarda número próprio:
/// pedido, separação, falta e troca continuam onde sempre estiveram, e aqui só são juntados.
/// </summary>
public static class Demand
{
    /// <summary>Uma linha de pedido já com troca, falta e situação resolvidas.</summary>
    private sealed record Row(Order Order, OrderLineItem Line, Product? Product, int SupplierId, string Wait, bool Active, bool Own, bool InApp,
        SupplierShortage? Shortage, bool Proposed, OrderCostEntry? Entry, decimal Units, string Measure)
    {
        public bool Removed => Shortage?.Status == "removed";
        public bool Confirmed => Active && !Removed && Wait.Length == 0;
        /// <summary>A fruta já está na mão da Fruvi (ou do cliente): não se pede nem se despede mais.</summary>
        public bool InHand => Order.Stage is OrderStage.Conferencia or OrderStage.EmRota or OrderStage.Entregue;
        public bool Separated => InHand || Line.Picked;
    }

    /// <summary>pix, card = esperando o dinheiro; cash = pagar na entrega, ainda sem aceite. Vazio = confirmado.</summary>
    private static string Waiting(Order o) => o.PaymentStatus == "pending" ? o.PaymentMethod == "card" ? "card" : "pix"
        : o.PaymentMethod == "none" && o.PaymentStatus == "none" && o.Stage == OrderStage.Novo ? "cash" : "";

    /// <summary>Recusado, cancelado, vencido, estornado ou arquivado não pede fruta.</summary>
    private static bool IsActive(Order o) => (o.PaymentStatus is "none" or "pending" or "paid") && o.Stage != OrderStage.Recusado && o.ReleasedAtUtc is null && o.ArchivedAtUtc is null;

    public static string Status(Order o, OrderLineItem l, SupplierShortage? f, bool proposed) =>
        o.Stage == OrderStage.Entregue ? f?.Status == "removed" ? "Não foi" : "Entregue"
        : f?.Status == "removed" ? "Saiu do pedido"
        : proposed ? "Substituição solicitada"
        : f?.Status == "open" ? f.Reason == SupplierPortal.Reasons[0] ? "Em falta" : f.Reason == SupplierPortal.Reasons[1] ? "Parcialmente atendido" : "Problema de qualidade"
        : o.Stage >= OrderStage.Conferencia || l.Picked ? l.ChangedQuantity < l.Quantity && l.ChangedProductId is null ? "Parcialmente atendido" : "Separado"
        : o.Stage == OrderStage.Separacao ? "Em separação" : o.Stage == OrderStage.Agendado ? "Confirmado" : "A confirmar";

    private static async Task<List<Row>> RowsAsync(FruviDbContext db, string day, CancellationToken ct)
    {
        var orders = await db.Orders.AsNoTracking().Include(o => o.LineItems).Where(o => o.DeliveryDate == day).AsSplitQuery().ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
        var main = await db.ProductProfiles.AsNoTracking().Where(p => p.MainSupplierId != null).ToDictionaryAsync(p => p.ProductId, p => p.MainSupplierId!.Value, ct);
        var suppliers = await db.Suppliers.AsNoTracking().Where(s => s.Active).Select(s => s.Id).ToListAsync(ct);
        var app = await db.SupplierOrders.AsNoTracking().Where(s => ids.Contains(s.OrderId)).ToDictionaryAsync(s => s.OrderId, s => s.SupplierId, ct);
        var connected = (await db.SupplierUsers.AsNoTracking().Where(u => u.Active).Select(u => u.SupplierId).ToListAsync(ct)).ToHashSet();
        var shortages = await db.SupplierShortages.AsNoTracking().Where(f => ids.Contains(f.OrderId)).ToDictionaryAsync(f => f.OrderLineItemId, ct);
        var proposed = (await db.OrderChanges.AsNoTracking().Where(c => ids.Contains(c.OrderId) && c.Status == "proposed").Select(c => c.OrderLineItemId).ToListAsync(ct)).ToHashSet();
        var entries = (await db.OrderCostEntries.AsNoTracking().Where(e => ids.Contains(e.OrderId)).ToListAsync(ct)).GroupBy(e => e.OrderLineItemId).ToDictionary(g => g.Key, g => g.First());
        return orders.SelectMany(o => o.LineItems.OrderBy(l => l.Id).Select(l =>
        {
            var product = products.GetValueOrDefault(l.NowProductId);
            var entry = entries.GetValueOrDefault(l.Id);
            // quem recebeu o pedido no aplicativo manda; depois, de quem veio o custo; depois, o fornecedor da ficha
            var supplier = app.TryGetValue(o.Id, out var s) ? s : entry is { SupplierId: > 0 } ? entry.SupplierId : main.GetValueOrDefault(l.NowProductId, suppliers.Count == 1 ? suppliers[0] : 0);
            var (measure, units) = Units(product, l.NowLabel, l.NowQuantity);
            return new Row(o, l, product, supplier, Waiting(o), IsActive(o), l.StockMilli > 0 && product?.OnDemand != true, app.ContainsKey(o.Id) && connected.Contains(supplier),
                shortages.GetValueOrDefault(l.Id), proposed.Contains(l.Id), entry, units, measure);
        })).ToList();
    }

    /// <summary>
    /// Só soma o que é da mesma apresentação: quilo com quilo, caixa fechada à parte, e o resto na embalagem em que é vendido
    /// (4 bandejas de 500 g, 2 lotes de 10 un), sem virar quilo nem unidade solta.
    /// </summary>
    public static (string Measure, decimal Units) Units(Product? p, string label, int quantity)
    {
        if (CostUnits.IsBox(label)) return ("caixa fechada", quantity);
        if (p is null) return (SupplierPortal.Porcao(label), quantity);
        var portion = CostUnits.PerPortion(p.SaleMode, p.Unit, label);
        if (p.SaleMode == "kg" && portion.WeightKg is { } kg) return ("kg", kg * quantity);
        return (p.Unit.Trim(), portion.Units * quantity);
    }

    private static decimal Sum(IEnumerable<Row> rows) => rows.Sum(r => r.Units);
    private static decimal Cents(decimal v) => ProfitabilityEngine.Cents(v);

    /// <summary>O que falta pedir de cada item: o que está valendo menos o que as listas anteriores já levaram.</summary>
    private static async Task<List<SupplyRequestItem>> DeltaAsync(FruviDbContext db, List<Row> rows, string day, int supplierId, CancellationToken ct)
    {
        var asked = await (from r in db.SupplyRequests.AsNoTracking()
                           join i in db.SupplyRequestItems.AsNoTracking() on r.Id equals i.SupplyRequestId
                           where r.Day == day && r.SupplierId == supplierId && r.Status != "void"
                           select i).ToListAsync(ct);
        var net = asked.GroupBy(i => (i.OrderLineItemId, i.ProductId, i.Label)).ToDictionary(g => g.Key, g => (Quantity: g.Sum(i => i.Quantity), Last: g.Last()));
        var wanted = rows.Where(r => r.SupplierId == supplierId && r.Confirmed && !r.Own && !r.InHand)
            .ToDictionary(r => (r.Line.Id, r.Line.NowProductId, SupplierPortal.Porcao(r.Line.NowLabel)));
        var delta = new List<SupplyRequestItem>();
        foreach (var (key, r) in wanted)
            if (r.Line.NowQuantity - net.GetValueOrDefault(key).Quantity is var more && more != 0 && !(net.Count == 0 && more < 0))
                delta.Add(new() { OrderId = r.Order.Id, OrderLineItemId = r.Line.Id, ProductId = r.Line.NowProductId, Name = r.Line.NowName, Label = key.Item3, Quantity = more });
        // pedido cancelado, item tirado ou trocado depois de pedir: a próxima lista avisa para não separar.
        // o que já foi separado por inteiro não volta atrás
        var delivered = rows.Where(r => r.InHand).Select(r => r.Line.Id).ToHashSet();
        foreach (var (key, had) in net.Where(n => n.Value.Quantity != 0 && !wanted.ContainsKey(n.Key) && !delivered.Contains(n.Key.OrderLineItemId)))
            delta.Add(new() { OrderId = had.Last.OrderId, OrderLineItemId = key.OrderLineItemId, ProductId = key.ProductId, Name = had.Last.Name, Label = key.Label, Quantity = -had.Quantity });
        return delta.OrderBy(d => d.Name, StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), false)).ThenBy(d => d.OrderId, StringComparer.Ordinal).ToList();
    }

    /// <summary>Tudo do dia para a tela da equipe. Custo e resultado só para quem pode ver custos.</summary>
    public static async Task<object> DayAsync(FruviDbContext db, string day, bool costs, CancellationToken ct)
    {
        var rows = await RowsAsync(db, day, ct);
        var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var profiles = await db.ProductProfiles.AsNoTracking().ToDictionaryAsync(p => p.ProductId, ct);
        var lists = await db.SupplyRequests.AsNoTracking().Include(r => r.Items).Where(r => r.Day == day).OrderBy(r => r.Number).ToListAsync(ct);
        var asked = lists.Where(r => r.Status != "void").SelectMany(r => r.Items).GroupBy(i => (i.OrderLineItemId, i.ProductId, i.Label)).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        decimal Asked(Row r) => r.InApp || r.InHand ? r.Units : r.Line.NowQuantity <= 0 ? 0m
            : r.Units * Math.Clamp(asked.GetValueOrDefault((r.Line.Id, r.Line.NowProductId, SupplierPortal.Porcao(r.Line.NowLabel))), 0, r.Line.NowQuantity) / r.Line.NowQuantity;

        var live = rows.Where(r => r.Active).ToList();
        object? Money(List<Row> g)
        {
            if (!costs) return null;
            var sure = g.Where(r => r.Confirmed).ToList();
            decimal? Of(Row r, decimal? unit) => unit is { } u ? u * r.Entry!.CostQuantity : null;
            var known = sure.Where(r => SupplierPortal.Custo(r.Entry) is not null).ToList();
            var confirmed = sure.Where(r => r.Entry?.ConfirmedUnitCost is not null).ToList();
            var revenue = known.Sum(r => r.Entry!.NetRevenue);
            return new
            {
                expected = Cents(sure.Sum(r => Of(r, r.Entry?.ExpectedUnitCost) ?? 0m)), confirmed = Cents(confirmed.Sum(r => Of(r, r.Entry!.ConfirmedUnitCost) ?? 0m)),
                unknown = sure.Count(r => SupplierPortal.Custo(r.Entry) is null), waiting = sure.Count - confirmed.Count,
                // quanto o custo conferido mudou o resultado em relação ao que se esperava no dia da venda
                impact = Cents(confirmed.Where(r => r.Entry!.ExpectedUnitCost is not null).Sum(r => (r.Entry!.ExpectedUnitCost!.Value - r.Entry.ConfirmedUnitCost!.Value) * r.Entry.CostQuantity)),
                revenue = Cents(revenue), margin = Cents(revenue - known.Sum(r => SupplierPortal.Custo(r.Entry)!.Value))
            };
        }

        var groups = live.GroupBy(r => (r.SupplierId, Id: r.Line.NowProductId.ToLowerInvariant(), r.Measure)).Select(g =>
        {
            var all = g.Where(r => !r.Removed).ToList();
            var sure = all.Where(r => r.Confirmed).ToList();
            var ask = sure.Where(r => !r.Own).ToList();
            var first = g.First();
            var profile = profiles.GetValueOrDefault(first.Line.NowProductId);
            return new
            {
                supplierId = g.Key.SupplierId, productId = first.Line.NowProductId, name = first.Line.NowName, measure = g.Key.Measure, imgKey = first.Product?.ImgKey ?? "", imageUrl = first.Product?.CustomImageUrl,
                variety = profile?.Variety ?? "", caliber = profile?.Caliber ?? "", presentation = profile?.Presentation ?? "",
                forecast = Sum(all.Where(r => r.Wait.Length > 0)), waitingPix = Sum(all.Where(r => r.Wait == "pix")), waitingCard = Sum(all.Where(r => r.Wait == "card")), waitingCash = Sum(all.Where(r => r.Wait == "cash")),
                confirmed = Sum(sure), own = Sum(sure.Where(r => r.Own)), asked = ask.Sum(Asked), missing = Math.Max(0m, Sum(ask) - ask.Sum(Asked)),
                separated = Sum(sure.Where(r => r.Separated)), delivered = Sum(sure.Where(r => r.Order.Stage == OrderStage.Entregue)),
                problems = g.Count(r => r.Shortage?.Status == "open" || r.Proposed), removed = Sum(g.Where(r => r.Removed)),
                pieces = sure.GroupBy(r => SupplierPortal.Porcao(r.Line.NowLabel)).OrderByDescending(p => p.Count()).Select(p => new { label = p.Key, quantity = p.Sum(r => r.Line.NowQuantity) }),
                orders = g.OrderBy(r => r.Order.DeliverySlotId).ThenBy(r => r.Order.Id).Select(r => new { id = r.Order.Id, lineId = r.Line.Id, customer = SupplierPortal.PrimeiroNome(r.Order.CustomerName), label = SupplierPortal.Porcao(r.Line.NowLabel), quantity = r.Line.NowQuantity, wait = r.Wait, status = Status(r.Order, r.Line, r.Shortage, r.Proposed) }),
                money = Money(all)
            };
        }).OrderBy(g => g.name, StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), false)).ToList();

        var pending = new List<object>();
        foreach (var id in rows.Select(r => r.SupplierId).Concat(lists.Select(l => l.SupplierId)).Distinct().OrderBy(i => i))
        {
            var mine = live.Where(r => r.SupplierId == id).ToList();
            var delta = id == 0 ? [] : await DeltaAsync(db, rows.Where(r => !r.InApp).ToList(), day, id, ct);
            pending.Add(new { id, name = suppliers.GetValueOrDefault(id, "Sem fornecedor"), inApp = mine.Any(r => r.InApp), orders = mine.Select(r => r.Order.Id).Distinct().Count(),
                toAdd = delta.Count(d => d.Quantity > 0), toRemove = delta.Count(d => d.Quantity < 0) });
        }

        return new
        {
            day, suppliers = pending, groups,
            orders = live.GroupBy(r => r.Order.Id).Select(g => g.First().Order).OrderBy(o => o.DeliverySlotId).ThenBy(o => o.CreatedAtUtc).Select(o => new
            {
                o.Id, customer = o.CustomerName, slot = SupplierPortal.Janela(o.DeliveryWindow), slotId = o.DeliverySlotId, stage = (int)o.Stage, wait = Waiting(o), method = o.PaymentMethod, o.Note,
                lines = live.Where(r => r.Order.Id == o.Id).Select(r => new
                {
                    r.Line.Id, productId = r.Line.NowProductId, name = r.Line.NowName, label = SupplierPortal.Porcao(r.Line.NowLabel), quantity = r.Line.NowQuantity, r.Line.Note,
                    was = r.Line.ChangedProductId is not null || r.Line.ChangedQuantity is not null ? $"{r.Line.Quantity} × {r.Line.ProductName} {SupplierPortal.Porcao(r.Line.Label)}".Trim() : null,
                    status = Status(o, r.Line, r.Shortage, r.Proposed), supplierId = r.SupplierId,
                    shortage = r.Shortage is { Status: "open" } f ? new { f.Id, f.Reason, f.AvailableQuantity } : null
                })
            }),
            totals = new
            {
                orders = live.Select(r => r.Order.Id).Distinct().Count(), confirmedOrders = live.Where(r => r.Wait.Length == 0).Select(r => r.Order.Id).Distinct().Count(),
                waitingPix = live.Where(r => r.Wait == "pix").Select(r => r.Order.Id).Distinct().Count(), waitingCard = live.Where(r => r.Wait == "card").Select(r => r.Order.Id).Distinct().Count(),
                waitingCash = live.Where(r => r.Wait == "cash").Select(r => r.Order.Id).Distinct().Count(),
                products = groups.Count(g => g.confirmed > 0), toAsk = groups.Count(g => g.missing > 0), problems = groups.Sum(g => g.problems),
                delivered = live.Where(r => r.Order.Stage == OrderStage.Entregue).Select(r => r.Order.Id).Distinct().Count(), money = Money(live.Where(r => !r.Removed).ToList())
            },
            changes = (await db.OrderChanges.AsNoTracking().Where(c => rows.Select(r => r.Order.Id).Contains(c.OrderId)).OrderBy(c => c.Id).ToListAsync(ct)).Select(c => OrderChanges.ForTeam(c, costs, true)),
            lists = lists.OrderByDescending(r => r.Id).Select(r => new { r.Id, r.SupplierId, supplier = suppliers.GetValueOrDefault(r.SupplierId, ""), r.Number, r.Status, r.CreatedBy, createdAtUtc = Utc(r.CreatedAtUtc), r.ClosedBy, items = r.Items.Count(i => i.Quantity > 0), removals = r.Items.Count(i => i.Quantity < 0) })
        };
    }

    /// <summary>Dias que têm pedido valendo, de ontem em diante, com quantos ainda esperam confirmação.</summary>
    public static async Task<object> DaysAsync(FruviDbContext db, CancellationToken ct)
    {
        var from = DateOnly.Parse(SupplierPortal.Dia(DateTime.UtcNow), CultureInfo.InvariantCulture).AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var orders = (await db.Orders.AsNoTracking().Where(o => o.DeliveryDate.CompareTo(from) >= 0 && o.ArchivedAtUtc == null && o.ReleasedAtUtc == null && o.Stage != OrderStage.Recusado).ToListAsync(ct)).Where(IsActive);
        return orders.GroupBy(o => o.DeliveryDate).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new { day = g.Key, orders = g.Count(), waiting = g.Count(o => Waiting(o).Length > 0) });
    }

    // ---------- listas numeradas ----------

    /// <summary>Fecha uma versão com tudo que ainda não foi pedido. Repetir sem novidade não cria outra lista.</summary>
    public static Task<(SupplyRequest? List, string? Error)> CreateListAsync(FruviDbContext db, string day, int supplierId, CancellationToken ct) =>
        OrderTransaction.RunAsync<(SupplyRequest?, string?)>(db, $"supply:{supplierId}:{day}", async () =>
        {
            if (!await db.Suppliers.AnyAsync(s => s.Id == supplierId, ct)) return (null, "Fornecedor não encontrado.");
            var rows = await RowsAsync(db, day, ct);
            if (rows.Any(r => r.SupplierId == supplierId && r.InApp)) rows = rows.Where(r => !r.InApp).ToList(); // já chegou no aplicativo dele
            var delta = await DeltaAsync(db, rows, day, supplierId, ct);
            if (delta.Count == 0) return (null, "Tudo que está confirmado já foi pedido. Não há lista nova para mandar.");
            var number = (await db.SupplyRequests.Where(r => r.SupplierId == supplierId && r.Day == day).MaxAsync(r => (int?)r.Number, ct) ?? 0) + 1;
            var list = new SupplyRequest { SupplierId = supplierId, Day = day, Number = number, CreatedBy = db.Actor, Items = delta };
            db.SupplyRequests.Add(list);
            db.ChangeReason = $"lista {number} do fornecedor para {day}";
            await db.SaveChangesAsync(ct);
            return (list, null);
        }, ct);

    public static async Task<string?> CloseListAsync(FruviDbContext db, int id, string status, CancellationToken ct)
    {
        var known = await db.SupplyRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (known is null) return "Lista não encontrada.";
        return await OrderTransaction.RunAsync<string?>(db, $"supply:{known.SupplierId}:{known.Day}", async () =>
        {
            var list = await db.SupplyRequests.FirstAsync(r => r.Id == id, ct);
            await db.Entry(list).ReloadAsync(ct);
            if (list.Status == status) return null;
            if (list.Status == "void") return "Essa lista foi anulada.";
            // a lista seguinte foi calculada contando com esta: anula-se da última para trás
            if (status == "void" && await db.SupplyRequests.AnyAsync(r => r.SupplierId == list.SupplierId && r.Day == list.Day && r.Number > list.Number && r.Status != "void", ct)) return "Anule primeiro a lista mais nova.";
            (list.Status, list.ClosedBy, list.ClosedAtUtc) = (status, db.Actor, DateTime.UtcNow);
            db.ChangeReason = status == "void" ? "lista anulada" : "lista enviada ao fornecedor";
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    public sealed record SheetLine(string Name, string Label, int Quantity);
    public sealed record SheetTotal(string Name, string Amount, string Pieces);
    public sealed record SheetOrder(string Id, string Customer, string Slot, List<SheetLine> Items);
    public sealed record Sheet(int Id, string Supplier, string Day, int Number, string Status, List<SheetTotal> Totals, List<SheetTotal> Remove, List<SheetOrder> Orders, string Message);

    /// <summary>
    /// A lista como o fornecedor recebe: produto, apresentação, quantidade, primeiro nome e horário.
    /// Sem preço, custo, sobrenome, telefone ou endereço.
    /// </summary>
    public static async Task<Sheet?> SheetAsync(FruviDbContext db, int id, CancellationToken ct)
    {
        var list = await db.SupplyRequests.AsNoTracking().Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (list is null) return null;
        var supplier = await db.Suppliers.AsNoTracking().Where(s => s.Id == list.SupplierId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "";
        var ids = list.Items.Select(i => i.OrderId).Distinct().ToList();
        var orders = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
        var productIds = list.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        List<SheetTotal> Totals(IEnumerable<SupplyRequestItem> items) => items.Select(i => (Item: i, Units: Units(products.GetValueOrDefault(i.ProductId), i.Label, Math.Abs(i.Quantity))))
            .GroupBy(x => (x.Item.ProductId, x.Item.Name, x.Units.Measure)).Select(g => new SheetTotal(g.Key.Name, Amount(g.Sum(x => x.Units.Units), g.Key.Measure),
                string.Join(", ", g.GroupBy(x => x.Item.Label).Select(p => $"{p.Sum(x => Math.Abs(x.Item.Quantity))} × {p.Key}")))).ToList();
        var add = Totals(list.Items.Where(i => i.Quantity > 0));
        var remove = Totals(list.Items.Where(i => i.Quantity < 0));
        var byOrder = list.Items.Where(i => i.Quantity > 0).GroupBy(i => i.OrderId).Select(g => new SheetOrder(g.Key, SupplierPortal.PrimeiroNome(orders.GetValueOrDefault(g.Key)?.CustomerName ?? ""),
            SupplierPortal.Janela(orders.GetValueOrDefault(g.Key)?.DeliveryWindow ?? ""), g.Select(i => new SheetLine(i.Name, i.Label, i.Quantity)).ToList())).OrderBy(o => o.Slot, StringComparer.Ordinal).ThenBy(o => o.Id, StringComparer.Ordinal).ToList();

        var date = DateOnly.ParseExact(list.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var text = new StringBuilder($"*Fruvi · entrega de {date:dd/MM}*\nLista {list.Number}{(list.Number > 1 ? " (só o que mudou desde a lista anterior)" : "")}\n");
        if (add.Count > 0) text.Append("\n*Separar*\n").AppendJoin('\n', add.Select(t => $"• {t.Name}: {t.Amount}{(t.Pieces.Contains(',') || t.Amount.EndsWith(" kg", StringComparison.Ordinal) ? $" ({t.Pieces})" : "")}")).Append('\n');
        if (remove.Count > 0) text.Append("\n*Não separar mais*\n").AppendJoin('\n', remove.Select(t => $"• {t.Name}: {t.Amount}")).Append('\n');
        text.Append("\nMe avisa se faltar algo.");
        return new(list.Id, supplier, list.Day, list.Number, list.Status, add, remove, byOrder, text.ToString());
    }

    public static string Amount(decimal units, string measure)
    {
        var n = units.ToString("0.###", CultureInfo.GetCultureInfo("pt-BR"));
        return measure == "kg" ? $"{n} kg" : measure == "1 un" ? $"{n} un" : $"{n} × {(measure.StartsWith("1 ", StringComparison.Ordinal) ? measure[2..] : measure)}";
    }

    public static string Csv(Sheet s)
    {
        static string Cell(string v)
        {
            // planilha executa o que começa com estes sinais
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
            return v.IndexOfAny([';', '"', '\n']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        }
        var text = new StringBuilder("Lista;Dia;Acao;Pedido;Cliente;Horario;Produto;Apresentacao;Quantidade\r\n");
        void Line(params string[] cells) => text.AppendJoin(';', cells.Select(Cell)).Append("\r\n");
        foreach (var o in s.Orders)
            foreach (var i in o.Items) Line(s.Number.ToString(CultureInfo.InvariantCulture), s.Day, "separar", o.Id, o.Customer, o.Slot, i.Name, i.Label, i.Quantity.ToString(CultureInfo.InvariantCulture));
        foreach (var r in s.Remove) Line(s.Number.ToString(CultureInfo.InvariantCulture), s.Day, "nao separar", "", "", "", r.Name, r.Pieces, r.Amount);
        return text.ToString();
    }

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
