using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Api.Suppliers;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Orders;

/// <summary>
/// Falta resolvida sem cancelar o pedido: diminuir a quantidade ou trocar por outro produto.
/// O item comprado fica como estava. Troca só vale com o sim do cliente, e diferença a mais nunca é cobrada.
/// </summary>
public static class OrderChanges
{
    public static readonly string[] Channels = ["whatsapp", "phone"];
    public sealed record Problem(string Error, string Code = "invalid");

    private sealed class Undo(Problem problem) : Exception(problem.Error) { public Problem Problem => problem; }

    private static bool Open(Order o) =>
        (o.PaymentStatus is "none" or "paid") && (o.Stage is OrderStage.Agendado or OrderStage.Separacao) && o.ReleasedAtUtc is null && o.ArchivedAtUtc is null;

    private static readonly Problem Closed = new("Esse pedido não está em separação.", "wrong_stage");

    /// <summary>Trava o pedido, relê tudo e desfaz a gravação inteira quando algo não couber.</summary>
    private static async Task<Problem?> InOrderAsync(FruviDbContext db, string orderId, Func<Order, Task<Problem?>> work, CancellationToken ct)
    {
        try
        {
            return await OrderTransaction.RunAsync<Problem?>(db, OrderTransaction.For(orderId), async () =>
            {
                var order = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
                if (order is null) return new("Pedido não encontrado.", "not_found");
                await db.Entry(order).ReloadAsync(ct);
                foreach (var l in order.LineItems) await db.Entry(l).ReloadAsync(ct);
                return await work(order) is { } problem ? throw new Undo(problem) : null;
            }, ct);
        }
        catch (Undo u) { db.ChangeTracker.Clear(); return u.Problem; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return new("Outra pessoa mexeu nesse item agora. Recarregue.", "conflict"); }
    }

    /// <summary>Quanto o cliente pagou pelo item, já com a parte dele nos descontos.</summary>
    private static decimal Paid(OrderLineItem line, OrderCostEntry? entry) => Math.Max(0m, entry?.NetRevenue ?? line.UnitPrice * line.Quantity);

    /// <summary>O que já voltou ao cliente nas mudanças deste item. A soma é feita aqui porque o SQLite não soma decimal.</summary>
    public static async Task<decimal> ReturnedAsync(FruviDbContext db, int lineId, CancellationToken ct) =>
        (await db.OrderChanges.AsNoTracking().Where(c => c.OrderLineItemId == lineId && c.Status == "applied").Select(c => c.Refund).ToListAsync(ct)).Sum();

    private static decimal? Cost(OrderCostEntry? e) => SupplierPortal.Custo(e);

    private static Task<OrderCostEntry?> EntryAsync(FruviDbContext db, int lineId, CancellationToken ct) => db.OrderCostEntries.FirstOrDefaultAsync(e => e.OrderLineItemId == lineId, ct);

    // ---------- a equipe avisa a falta ----------

    public static Task<Problem?> ReportAsync(FruviDbContext db, string orderId, int lineId, string? reason, int? available, CancellationToken ct) => InOrderAsync(db, orderId, async order =>
    {
        if (!Open(order)) return Closed;
        if (order.LineItems.FirstOrDefault(l => l.Id == lineId) is not { } line) return new("Item não encontrado.", "not_found");
        return await SupplierPortal.RegistrarFaltaAsync(db, order, line, reason, available, ct) is { } p ? new(p.Error, p.Code) : null;
    }, ct);

    // ---------- mandar menos ----------

    /// <summary>Manda o que tem. A parte que não vai volta para o cliente; o fornecedor só recebe pelo que mandar.</summary>
    public static async Task<Problem?> ReduceAsync(FruviDbContext db, int shortageId, int quantity, CancellationToken ct)
    {
        var orderId = await db.SupplierShortages.AsNoTracking().Where(f => f.Id == shortageId).Select(f => f.OrderId).FirstOrDefaultAsync(ct);
        return orderId is null ? new("Aviso não encontrado.", "not_found") : await InOrderAsync(db, orderId, async order =>
        {
            var shortage = await db.SupplierShortages.FirstAsync(f => f.Id == shortageId, ct);
            await db.Entry(shortage).ReloadAsync(ct);
            if (shortage.Status != "open") return new("Esse aviso já foi resolvido.", "wrong_stage");
            if (!Open(order)) return Closed;
            var line = order.LineItems.First(l => l.Id == shortage.OrderLineItemId);
            if (quantity < 1 || quantity >= line.NowQuantity) return new($"Escolha de 1 a {line.NowQuantity - 1}. Para não mandar nada, tire o item.");
            if (await PendingAsync(db, line.Id, ct)) return new("Tem uma troca esperando a resposta do cliente. Cancele a proposta antes.", "waiting");

            var entry = await EntryAsync(db, line.Id, ct);
            var paid = Paid(line, entry);
            // já houve devolução numa mudança anterior deste item: a conta parte do que sobrou
            var before = await ReturnedAsync(db, line.Id, ct);
            var refund = ProfitabilityEngine.Cents((paid - before) * (line.NowQuantity - quantity) / line.NowQuantity);
            var change = Draft(order, line, entry, "reduce", shortage.Reason, db.Actor);
            (change.ProductId, change.Name, change.Label, change.Quantity) = (line.NowProductId, line.NowName, line.NowLabel, quantity);
            change.Total = ProfitabilityEngine.Cents(line.UnitPrice * quantity);
            change.Refund = Math.Max(0m, refund);
            if (entry is not null)
            {
                var share = (decimal)quantity / line.NowQuantity;
                entry.CostQuantity = Math.Round(entry.CostQuantity * share, 4);
                entry.WeightKg = entry.WeightKg is { } kg ? Math.Round(kg * share, 4) : null;
                entry.Quantity = quantity;
                entry.Version++;
            }
            // o que não existia não volta para a contagem se o pedido cair depois
            line.StockMilli = (int)((long)line.StockMilli * quantity / line.NowQuantity);
            line.LimitMilli = (int)((long)line.LimitMilli * quantity / line.NowQuantity);
            change.Cost = Cost(entry);
            Answer(change, "applied", "team", db.Actor, "");
            line.ChangedQuantity = quantity;
            Settle(shortage, db.Actor);
            db.OrderChanges.Add(change);
            db.ChangeReason = $"vai {quantity} de {line.NowName}: {shortage.Reason}";
            await db.SaveChangesAsync(ct);
            return await RefundAsync(db, order, ct);
        }, ct);
    }

    // ---------- trocar por outro ----------

    public sealed record Proposal(int LineId, string? ProductId, string? Label, int Quantity, string? Reason);

    /// <summary>Monta a proposta com preço e custo de hoje. Nada muda no pedido até o cliente responder.</summary>
    public static async Task<(OrderChange? Change, Problem? Problem)> ProposeAsync(FruviDbContext db, string orderId, Proposal p, IPricingEngine pricing, CancellationToken ct)
    {
        OrderChange? made = null;
        var problem = await InOrderAsync(db, orderId, async order =>
        {
            if (!Open(order)) return Closed;
            if (order.LineItems.FirstOrDefault(l => l.Id == p.LineId) is not { } line) return new("Item não encontrado.", "not_found");
            if (p.Quantity is < 1 or > 99) return new("Informe a quantidade.");
            if (await db.SupplierShortages.AsNoTracking().AnyAsync(f => f.OrderLineItemId == line.Id && f.Status == "removed", ct)) return new("Esse item já saiu do pedido.", "wrong_stage");
            if (await PendingAsync(db, line.Id, ct)) return new("Já tem uma troca esperando a resposta do cliente.", "waiting");
            if (line.ChangedProductId is not null) return new("Esse item já foi trocado uma vez. Se faltar de novo, diminua ou tire.", "changed");
            var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == p.ProductId, ct);
            if (product is null || !product.Active || Supply.Out(product, DateTime.UtcNow)) return new("Escolha um produto que esteja à venda.", "product");
            if (product.Id == line.ProductId) return new("É o mesmo produto. Para mandar menos, use diminuir.", "product");
            var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active && !c.FirstOrderOnly).ToListAsync(ct);
            await Pricing.ContributionFloors.ApplyAsync(db, [product], ct);
            var price = pricing.ResolveLinePrice(product, p.Label, campaigns);
            if (!price.LabelRecognized) return new("Essa porção não existe para o produto escolhido.", "label");

            var entry = await EntryAsync(db, line.Id, ct);
            var change = Draft(order, line, entry, "substitute", string.IsNullOrWhiteSpace(p.Reason) ? "Em falta" : Redact.Text(p.Reason.Trim()), db.Actor);
            (change.ProductId, change.Name, change.Label, change.Quantity) = (product.Id, product.Name, price.Label, p.Quantity);
            change.Total = ProfitabilityEngine.Cents(price.UnitPrice * p.Quantity);
            change.Cost = CostOf(product, price.Label, p.Quantity).Total;
            // compara com os mesmos descontos do pedido: quem comprou com 10% de cupom continua com 10%
            var full = line.UnitPrice * line.Quantity;
            var keep = full > 0 ? Paid(line, entry) / full : 1m;
            var earlier = await ReturnedAsync(db, line.Id, ct);
            var difference = ProfitabilityEngine.Cents(Paid(line, entry) - earlier - change.Total * keep);
            (change.Refund, change.Absorbed) = (Math.Max(0m, difference), Math.Max(0m, -difference));
            db.OrderChanges.Add(change);
            db.ChangeReason = $"proposta de troca: {line.NowName} por {product.Name}";
            await db.SaveChangesAsync(ct);
            made = change;
            return null;
        }, ct);
        return (problem is null ? made : null, problem);
    }

    /// <param name="owner">Preenchido quando é o próprio cliente respondendo: só responde pelo pedido dele.</param>
    public static async Task<Problem?> AnswerAsync(FruviDbContext db, int changeId, bool accept, string channel, string note, string? owner, CancellationToken ct)
    {
        var orderId = await db.OrderChanges.AsNoTracking().Where(c => c.Id == changeId).Select(c => c.OrderId).FirstOrDefaultAsync(ct);
        return orderId is null ? new("Troca não encontrada.", "not_found") : await InOrderAsync(db, orderId, async order =>
        {
            if (owner is not null && order.UserId != owner) return new("Troca não encontrada.", "not_found");
            var change = await db.OrderChanges.FirstAsync(c => c.Id == changeId, ct);
            await db.Entry(change).ReloadAsync(ct);
            if (change.Status == (accept ? "applied" : "refused")) return null; // o mesmo toque duas vezes
            if (change.Status != "proposed") return new("Essa troca já foi respondida.", "answered");
            if (!Open(order)) return Closed;
            var clean = Redact.Text(note);
            db.ChangeReason = accept ? "cliente aceitou a troca" : "cliente não quis a troca";
            if (!accept)
            {
                Answer(change, "refused", channel, db.Actor, clean);
                await db.SaveChangesAsync(ct);
                return null; // a falta continua aberta: a equipe diminui, tira ou cancela
            }

            var line = order.LineItems.First(l => l.Id == change.OrderLineItemId);
            var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == change.ProductId, ct);
            if (product is null || !product.Active || Supply.StateOf(product, DateTime.UtcNow) == Supply.Unavailable) return new($"{change.Name} não está mais disponível. A equipe vai propor outra opção.", "product");
            // o produto novo respeita contagem e limite como numa compra; o antigo não volta, porque não existia
            var probe = new OrderLineItem { ProductId = product.Id, Label = change.Label, Quantity = change.Quantity };
            var byId = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase) { [product.Id] = product };
            if (await StockControl.TakeAsync(db, byId, [probe], ct) is not null || await Supply.TakeAsync(db, byId, [probe], ct) is not null)
                return new($"{change.Name} não está mais disponível nessa quantidade. A equipe vai propor outra opção.", "product");
            (line.StockMilli, line.LimitMilli, line.LimitSeq) = (probe.StockMilli, probe.LimitMilli, probe.LimitSeq);
            (line.ChangedProductId, line.ChangedName, line.ChangedLabel, line.ChangedQuantity) = (change.ProductId, change.Name, change.Label, change.Quantity);
            line.Picked = false;
            if (await EntryAsync(db, line.Id, ct) is { } entry) await RecostAsync(db, entry, product, change, ct);
            Answer(change, "applied", channel, db.Actor, clean);
            if (await db.SupplierShortages.FirstOrDefaultAsync(f => f.OrderLineItemId == line.Id && f.Status == "open", ct) is { } shortage) Settle(shortage, db.Actor);
            await db.SaveChangesAsync(ct);
            return await RefundAsync(db, order, ct);
        }, ct);
    }

    public static async Task<Problem?> WithdrawAsync(FruviDbContext db, int changeId, CancellationToken ct)
    {
        var orderId = await db.OrderChanges.AsNoTracking().Where(c => c.Id == changeId).Select(c => c.OrderId).FirstOrDefaultAsync(ct);
        return orderId is null ? new("Troca não encontrada.", "not_found") : await InOrderAsync(db, orderId, async _ =>
        {
            var change = await db.OrderChanges.FirstAsync(c => c.Id == changeId, ct);
            await db.Entry(change).ReloadAsync(ct);
            if (change.Status != "proposed") return new("Essa troca já foi respondida.", "answered");
            Answer(change, "cancelled", "team", db.Actor, "");
            db.ChangeReason = "proposta de troca retirada";
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    /// <summary>O item apareceu e o pedido foi fechado como comprado: a proposta que o cliente ainda não respondeu deixa de valer. Quem chama salva.</summary>
    public static async Task DropPendingAsync(FruviDbContext db, IReadOnlyCollection<string> orderIds, CancellationToken ct)
    {
        foreach (var c in await db.OrderChanges.Where(c => orderIds.Contains(c.OrderId) && c.Status == "proposed").ToListAsync(ct))
            Answer(c, "cancelled", "team", db.Actor, "O item foi encontrado e separado.");
    }

    public static Task<bool> PendingAsync(FruviDbContext db, int lineId, CancellationToken ct) => db.OrderChanges.AnyAsync(c => c.OrderLineItemId == lineId && c.Status == "proposed", ct);

    // ---------- contas ----------

    private static OrderChange Draft(Order order, OrderLineItem line, OrderCostEntry? entry, string kind, string reason, string by) => new()
    {
        OrderId = order.Id, OrderLineItemId = line.Id, Kind = kind, Reason = reason, CreatedBy = by,
        FromProductId = line.NowProductId, FromName = line.NowName, FromLabel = line.NowLabel, FromQuantity = line.NowQuantity,
        FromTotal = Paid(line, entry), FromCost = Cost(entry)
    };

    private static void Answer(OrderChange c, string status, string channel, string by, string note)
    {
        (c.Status, c.Channel, c.AnsweredBy, c.AnsweredAtUtc, c.AnswerNote) = (status, channel, by, DateTime.UtcNow, note.Length > 300 ? note[..300] : note);
        c.Version++;
    }

    private static void Settle(SupplierShortage s, string by) => (s.Status, s.DecidedAtUtc, s.DecidedBy) = ("kept", DateTime.UtcNow, by);

    private static (decimal? Unit, decimal Quantity, decimal? Kg, decimal? Total) CostOf(Product p, string label, int quantity)
    {
        if (CostUnits.IsBox(label)) return (p.BoxCost, quantity, null, p.BoxCost * quantity);
        var (units, kg) = CostUnits.PerPortion(p.SaleMode, p.Unit, label);
        var unit = p.Cost > 0m ? p.Cost : (decimal?)null;
        return (unit, Math.Round(units * quantity, 4), kg * quantity, unit * units * quantity);
    }

    /// <summary>O custo do item passa a ser o do produto que vai de verdade. A receita não muda: o que sobra é devolvido à parte.</summary>
    private static async Task RecostAsync(FruviDbContext db, OrderCostEntry entry, Product product, OrderChange change, CancellationToken ct)
    {
        var cost = CostOf(product, change.Label, change.Quantity);
        var history = await db.ProductCostHistory.AsNoTracking().Where(h => h.ProductId == product.Id && h.Kind != "purchase").OrderByDescending(h => h.Id).FirstOrDefaultAsync(ct);
        var known = history is not null && Math.Round(history.Cost, 4) == Math.Round(product.Cost, 4) && !CostUnits.IsBox(change.Label);
        (entry.ProductId, entry.SaleMode, entry.CommercialUnit, entry.Quantity) = (product.Id, product.SaleMode, change.Label, change.Quantity);
        (entry.CostQuantity, entry.WeightKg, entry.ExpectedUnitCost, entry.ConfirmedUnitCost) = (cost.Quantity, cost.Kg, cost.Unit, null);
        (entry.CostSource, entry.SupplierId, entry.PriceListId, entry.CostHistoryId, entry.SupplierListPrice) =
            (cost.Unit is null ? "unknown" : "substitution", known ? history!.SupplierId : entry.SupplierId, known ? history!.PriceListId : 0, known ? history!.Id : 0, known ? history!.ListPrice : null);
        entry.Version++;
        change.Cost = Cost(entry);
    }

    private static async Task<Problem?> RefundAsync(FruviDbContext db, Order order, CancellationToken ct) =>
        order.PaymentStatus != "paid" ? null : await SupplierPortal.DevolverAsync(db, order, "pending", ct) is { } error ? new(error, "over_received") : null;

    // ---------- leitura ----------

    /// <summary>O que o cliente vê: o que sai, o que entra e quanto volta. Nada de custo, margem ou diferença que a Fruvi absorve.</summary>
    public static object ForCustomer(OrderChange c) => new
    {
        c.Id, c.OrderId, lineId = c.OrderLineItemId, c.Kind, c.Status, c.Reason, from = new { name = c.FromName, label = c.FromLabel, quantity = c.FromQuantity },
        to = new { c.ProductId, name = c.Name, label = c.Label, quantity = c.Quantity }, c.Refund
    };

    public static object ForTeam(OrderChange c, bool costs, bool money) => new
    {
        c.Id, c.OrderId, lineId = c.OrderLineItemId, c.Kind, c.Status, c.Reason, from = new { name = c.FromName, label = c.FromLabel, quantity = c.FromQuantity },
        to = new { c.ProductId, name = c.Name, label = c.Label, quantity = c.Quantity }, c.Refund, c.Absorbed, c.CreatedBy, createdAtUtc = Utc(c.CreatedAtUtc), c.Channel, c.AnsweredBy, answeredAtUtc = Utc(c.AnsweredAtUtc), c.AnswerNote,
        // antes de taxa e tributo: só preço menos custo do item
        paid = money ? c.FromTotal : (decimal?)null,
        marginBefore = costs && c.FromCost is { } a ? ProfitabilityEngine.Cents(c.FromTotal - a) : (decimal?)null,
        marginAfter = costs && c.Cost is { } b ? ProfitabilityEngine.Cents(c.FromTotal - c.Refund - b) : (decimal?)null
    };

    private static DateTime? Utc(DateTime? d) => d is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
}
