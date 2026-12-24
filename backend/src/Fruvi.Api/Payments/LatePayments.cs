using Fruvi.Api.Catalog;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>
/// Dinheiro que entrou depois do prazo. O pagamento já ficou registrado e virou pendência; aqui a equipe escolhe entre
/// refazer a entrega, se ainda couber, ou devolver. Nada passa por cima de vaga, disponibilidade ou limite de cupom.
/// </summary>
public static class LatePayments
{
    public sealed record Result(bool Ok, string? Error = null, string Code = "", IReadOnlyList<string>? Problems = null);

    public static async Task<List<object>> OpenAsync(FruviDbContext db, CancellationToken ct) =>
        (await (from i in db.FinancialIssues.AsNoTracking()
                join o in db.Orders.AsNoTracking() on i.OrderId equals o.Id
                where i.Kind == "late_payment" && i.Status == "open"
                orderby i.Id
                select new { i.Id, i.Amount, i.CreatedAtUtc, o }).ToListAsync(ct))
        .Select(x => (object)new { issueId = x.Id, orderId = x.o.Id, customer = x.o.CustomerName, amount = x.Amount, paidAtUtc = DateTime.SpecifyKind(x.CreatedAtUtc, DateTimeKind.Utc), window = x.o.DeliveryWindow, day = x.o.DeliveryDate, slotId = x.o.DeliverySlotId, canReopen = x.o.Stage == OrderStage.Recusado && x.o.PaymentStatus == "paid" }).ToList();

    /// <param name="acceptCoupon">A equipe viu que o cupom já esgotou e aceita manter o desconto que o cliente pagou.</param>
    public static async Task<Result> ReopenAsync(FruviDbContext db, string orderId, string? day, string? slot, bool acceptCoupon, CancellationToken ct)
    {
        // a mesma fila da criação de pedidos: vaga, quantidade e cupom não podem ser usados duas vezes
        var result = await OrderTransaction.RunAsync(db, OrderTransaction.Create, () => OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var order = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return new Result(false, "Pedido não encontrado.", "not_found");
            await db.Entry(order).ReloadAsync(ct);
            var issue = await db.FinancialIssues.FirstOrDefaultAsync(i => i.OrderId == orderId && i.Kind == "late_payment" && i.Status == "open", ct);
            if (issue is null || order.PaymentStatus != "paid" || order.Stage != OrderStage.Recusado)
                return new Result(false, "Esse pedido não tem pagamento atrasado para resolver.", "wrong_stage");

            var problems = new List<string>();
            var check = await DeliveryRules.CheckSlotAsync(db, string.IsNullOrWhiteSpace(slot) ? order.DeliverySlotId : slot, string.IsNullOrWhiteSpace(day) ? order.DeliveryDate : day, ct);
            if (!check.Ok) problems.Add(check.Error ?? "O horário não está mais disponível.");
            var ids = order.LineItems.Select(l => l.ProductId).Distinct().ToList();
            var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
            var now = DateTime.UtcNow;
            foreach (var line in order.LineItems)
                if (!products.TryGetValue(line.ProductId, out var p) || !p.Active || Supply.Out(p, now) || Supply.StateOf(p, now) == Supply.Consult) problems.Add($"{line.ProductName} não está disponível.");
            if (!acceptCoupon && !string.IsNullOrEmpty(order.AppliedCouponCode) && await db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == order.AppliedCouponCode, ct) is { } coupon
                && await CouponUsage.BlockAsync(db, coupon, order.UserId, now, ct) is { } blocked)
                problems.Add($"Cupom {coupon.Code}: {blocked}");
            if (problems.Count > 0) return new Result(false, "Não dá para refazer do jeito que estava.", problems.All(p => p.StartsWith("Cupom ", StringComparison.Ordinal)) ? "coupon" : "limits", problems);

            var lines = order.LineItems.ToList();
            if (await StockControl.TakeAsync(db, products, lines, ct) is { } gone) return new Result(false, "Não dá para refazer do jeito que estava.", "limits", [$"{gone.Name} não tem a quantidade do pedido."]);
            if (await Supply.TakeAsync(db, products, lines, ct) is { } scarce)
            {
                await StockControl.ReturnAsync(db, lines, ct);
                return new Result(false, "Não dá para refazer do jeito que estava.", "limits", [$"{scarce.Name} não tem a quantidade do pedido."]);
            }
            if (order.DeliveryDate != check.Date || order.DeliverySlotId != check.Slot!.Id)
                order.DeliveryWindow = $"{DateOnly.ParseExact(check.Date!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture):dd/MM} · {check.Slot!.Label}";
            (order.DeliveryDate, order.DeliverySlotId) = (check.Date!, check.Slot!.Id);
            (order.Stage, order.RejectedAtUtc, order.RejectReason, order.ReleasedAtUtc) = (OrderStage.Novo, null, "", null);
            (issue.Status, issue.Resolution, issue.ResolvedBy, issue.ResolvedAtUtc) = ("resolved", $"Pedido refeito para {order.DeliveryWindow}. O dinheiro ficou no pedido.", db.Actor, now);
            db.ChangeReason = "pago fora do prazo: pedido refeito";
            PaymentService.RecordPurchase(db, order);
            await db.SaveChangesAsync(ct);
            await Suppliers.SupplierPortal.AssignAsync(db, order.Id, ct);
            await db.SaveChangesAsync(ct);
            return new Result(true);
        }, ct), ct);
        if (!result.Ok) db.ChangeTracker.Clear();
        return result;
    }
}
