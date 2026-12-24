using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>Grava o retrato econômico do pedido no momento da venda e as confirmações feitas depois.</summary>
public static class OrderCostRecorder
{
    /// <summary>
    /// Chamar dentro da transação que criou o pedido, depois do primeiro SaveChanges (as linhas já têm número).
    /// Quem chama salva.
    /// </summary>
    /// <param name="couponFor">Em quais itens o cupom valeu na hora da compra; nulo = em todos.</param>
    public static async Task RecordAsync(FruviDbContext db, Order order, IReadOnlyDictionary<string, Product> products, IPricingEngine pricing, CancellationToken ct,
        Func<OrderLineItem, bool>? couponFor = null)
    {
        var policy = await db.CommercialPolicies.AsNoTracking().FirstOrDefaultAsync(ct);
        var version = policy?.Version ?? 0;
        var ids = order.LineItems.Select(l => l.ProductId).Distinct().ToList();
        var history = await db.ProductCostHistory.AsNoTracking().Where(h => ids.Contains(h.ProductId) && h.Kind != "purchase").ToListAsync(ct);
        var latest = history.GroupBy(h => h.ProductId).ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.Id).First(), StringComparer.OrdinalIgnoreCase);
        var shares = Allocate(order, couponFor);

        db.OrderFinancialSnapshots.Add(new OrderFinancialSnapshot
        {
            OrderId = order.Id, PolicyVersion = version,
            PixFeePct = policy?.PixFeePct ?? policy?.PaymentFeePct,
            CardFeePct = policy?.CardFeePct ?? policy?.PaymentFeePct,
            CashFeePct = policy?.CashFeePct,
            InstallmentFeePct = policy?.InstallmentFeePct,
            TaxPct = policy?.TaxPct,
            PackagingEstimate = policy?.PackagingPerOrder,
            LogisticsEstimate = policy?.LogisticsPerOrder,
            OtherCostPerUnit = policy?.OtherCostPerUnit
        });

        foreach (var line in order.LineItems)
        {
            var entry = Skeleton(order, line, products.GetValueOrDefault(line.ProductId), shares[line.Id]);
            entry.PolicyVersion = version;
            if (products.GetValueOrDefault(line.ProductId) is { } product)
            {
                // preço de catálogo da porção, sem promoção
                entry.ListPrice = Math.Max(line.UnitPrice, pricing.ResolveLinePrice(product, line.Label, []).UnitPrice);
                entry.DiscountAmount += (entry.ListPrice - line.UnitPrice) * line.Quantity;
                if (CostUnits.IsBox(line.Label))
                {
                    if (product.BoxCost is > 0m) { entry.ExpectedUnitCost = product.BoxCost; entry.CostSource = "box"; }
                }
                else if (product.Cost > 0m)
                {
                    entry.ExpectedUnitCost = product.Cost;
                    entry.CostSource = "product";
                    if (latest.TryGetValue(line.ProductId, out var h) && Math.Round(h.Cost, 4) == Math.Round(product.Cost, 4))
                    {
                        entry.CostSource = h.Kind == "approved" ? "approved_table" : h.Kind;
                        entry.SupplierId = h.SupplierId;
                        entry.PriceListId = h.PriceListId;
                        entry.CostHistoryId = h.Id;
                        entry.SupplierListPrice = h.ListPrice;
                    }
                }
            }
            db.OrderCostEntries.Add(entry);
        }
    }

    /// <summary>
    /// Parte de cada item nos descontos do pedido. Pedido antigo sem retrato não guardou em quais itens o cupom valeu:
    /// ali o cupom continua repartido por todos, em vez de adivinhar pela regra de hoje.
    /// </summary>
    private static Dictionary<int, decimal> Allocate(Order order, Func<OrderLineItem, bool>? couponFor = null)
    {
        var lines = order.LineItems.OrderBy(l => l.Id).ToList();
        var shares = DiscountShares.Split(lines.Select(l => l.UnitPrice * l.Quantity).ToList(), order.Discount, order.CouponDiscount, couponFor is null ? null : i => couponFor(lines[i]));
        return lines.Select((l, i) => (l.Id, Share: shares[i])).ToDictionary(x => x.Id, x => x.Share);
    }

    private static OrderCostEntry Skeleton(Order order, OrderLineItem line, Product? product, decimal discountShare)
    {
        var (units, kg) = product is null ? (1m, (decimal?)null) : CostUnits.PerPortion(product.SaleMode, product.Unit, line.Label);
        var box = CostUnits.IsBox(line.Label);
        return new OrderCostEntry
        {
            OrderId = order.Id, OrderLineItemId = line.Id, ProductId = line.ProductId,
            SaleMode = product?.SaleMode ?? "un", CommercialUnit = line.Label, Quantity = line.Quantity,
            CostQuantity = Math.Round((box ? 1m : units) * line.Quantity, 4),
            WeightKg = box || kg is null ? null : Math.Round(kg.Value * line.Quantity, 4),
            ListPrice = line.UnitPrice, DiscountAmount = discountShare,
            NetRevenue = line.UnitPrice * line.Quantity - discountShare
        };
    }

    public sealed record Result(bool Ok, string? Error = null, bool NotFound = false);

    /// <summary>Confirma o custo de uma linha (inclusive de pedido antigo, sem registro). Autorizado e auditado.</summary>
    public static Task<Result> ConfirmCostAsync(FruviDbContext db, string orderId, int lineId, decimal unitCost, string note, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            var line = order?.LineItems.FirstOrDefault(l => l.Id == lineId);
            if (order is null || line is null) return new Result(false, "Item não encontrado.", true);
            var entry = await db.OrderCostEntries.FirstOrDefaultAsync(e => e.OrderLineItemId == lineId, ct);
            if (entry is null)
            {
                var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == line.ProductId, ct);
                entry = Skeleton(order, line, product, Allocate(order)[line.Id]);
                entry.CostSource = "confirmed";
                db.OrderCostEntries.Add(entry);
            }
            else await db.Entry(entry).ReloadAsync(ct);
            entry.ConfirmedUnitCost = Math.Round(unitCost, 4);
            entry.ConfirmedBy = db.Actor;
            entry.ConfirmedAtUtc = DateTime.UtcNow;
            entry.ConfirmNote = note;
            entry.Version++;
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return new Result(true);
        }, ct);

    /// <summary>
    /// Usa o custo que valia no dia da venda. Continua sendo estimativa (é tabela, não nota): não vira "confirmado".
    /// Quem chama já conferiu a prova.
    /// </summary>
    public static Task<Result> UseHistoryAsync(FruviDbContext db, Order order, OrderLineItem line, PendingCosts.Evidence evidence, string note, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(order.Id), async () =>
        {
            var entry = await db.OrderCostEntries.FirstOrDefaultAsync(e => e.OrderLineItemId == line.Id, ct);
            if (entry is null)
            {
                var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == line.ProductId, ct);
                db.OrderCostEntries.Add(entry = Skeleton(order, line, product, Allocate(order)[line.Id]));
            }
            else await db.Entry(entry).ReloadAsync(ct);
            entry.ExpectedUnitCost = evidence.UnitCost;
            entry.CostSource = "history";
            entry.CostHistoryId = evidence.HistoryId;
            entry.ConfirmedBy = db.Actor;
            entry.ConfirmedAtUtc = DateTime.UtcNow;
            var text = $"Custo de {evidence.Date:dd/MM/yyyy} (histórico {evidence.HistoryId}). {note}";
            entry.ConfirmNote = text.Length > 200 ? text[..200] : text;
            entry.Version++;
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return new Result(true);
        }, ct);

    /// <summary>Valores reais do pedido (tributo, embalagem, logística, outros). Campo que não vier não muda.</summary>
    public static Task<Result> ConfirmExtrasAsync(FruviDbContext db, string orderId, IReadOnlyDictionary<string, decimal?> values, string note, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            if (!await db.Orders.AnyAsync(o => o.Id == orderId, ct)) return new Result(false, "Pedido não encontrado.", true);
            var snapshot = await db.OrderFinancialSnapshots.FirstOrDefaultAsync(s => s.OrderId == orderId, ct);
            if (snapshot is null) db.OrderFinancialSnapshots.Add(snapshot = new OrderFinancialSnapshot { OrderId = orderId });
            else await db.Entry(snapshot).ReloadAsync(ct);
            foreach (var (field, value) in values)
                switch (field)
                {
                    case "tax": snapshot.TaxConfirmed = value; break;
                    case "packaging": snapshot.PackagingConfirmed = value; break;
                    case "logistics": snapshot.LogisticsConfirmed = value; break;
                    case "other": snapshot.OtherConfirmed = value; break;
                }
            snapshot.ConfirmedBy = db.Actor;
            snapshot.ConfirmedAtUtc = DateTime.UtcNow;
            snapshot.Version++;
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return new Result(true);
        }, ct);
}
