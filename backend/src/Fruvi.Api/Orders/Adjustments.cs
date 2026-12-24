using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Orders;

/// <summary>
/// Ajustes parciais de um pedido. Registra o que a Fruvi deve devolver e o que já devolveu por fora;
/// não chama o provedor de pagamento. A soma nunca passa do que foi efetivamente recebido.
/// </summary>
public static class Adjustments
{
    public static readonly string[] Kinds = ["unavailable", "weight", "missing", "substitution", "return", "commercial"];

    public sealed record Summary(decimal Received, decimal Pending, decimal Settled, decimal Available, bool CashToConfirm = false);

    /// <summary>Registro de que alguém conferiu o dinheiro "na entrega". Entregar não é o mesmo que receber.</summary>
    public const string CashEvent = "cash_received";

    /// <summary>Pendências que são, elas mesmas, uma devolução deste pedido.</summary>
    public static readonly string[] RefundKinds = ["cancelled_paid", "refund_requested", "refund_partial", "refund_done"];

    /// <summary>Pago online, ou "pagar na entrega" com o recebimento confirmado.</summary>
    public static async Task<decimal> ReceivedAsync(FruviDbContext db, Order order, CancellationToken ct) =>
        order.PaymentStatus == "paid" || (order.PaymentMethod == "none" && await CashConfirmedAsync(db, order.Id, ct)) ? order.Total : 0m;

    private static Task<bool> CashConfirmedAsync(FruviDbContext db, string orderId, CancellationToken ct) =>
        db.PaymentLogs.AsNoTracking().AnyAsync(l => l.OrderId == orderId && l.Event == CashEvent, ct);

    public static async Task<Summary> SummaryAsync(FruviDbContext db, Order order, CancellationToken ct)
    {
        var list = await db.FinancialAdjustments.AsNoTracking().Where(a => a.OrderId == order.Id && a.Status != "void").ToListAsync(ct);
        var pending = list.Where(a => a.Status == "pending").Sum(a => a.Amount);
        var settled = list.Where(a => a.Status == "settled").Sum(a => a.Amount);
        var issues = await db.FinancialIssues.AsNoTracking().Where(i => i.OrderId == order.Id).ToListAsync(ct);
        // cancelado ou pago fora do prazo já promete devolver o que sobrou: nada mais a ajustar
        var fullRefund = issues.Any(i => i.Kind == "cancelled_paid" || (i.Kind == "late_payment" && i.Status == "open"));
        // um pedido de estorno já resolvido não conta: pode ter sido negado, e o que foi devolvido entra como parcial ou total
        var requested = issues.Where(i => i.Kind == "refund_requested" && i.Status == "open").Sum(i => i.Amount);
        // na dúvida entre "é o mesmo dinheiro" e "são dois", o limite usa o maior: nunca libera devolver a mais
        var back = (await Money.RefundReader.OneAsync(db, order.Id, ct)).Result.Possible;
        var received = await ReceivedAsync(db, order, ct);
        var available = fullRefund ? 0m : Math.Max(0m, received - pending - requested - back);
        var cashToConfirm = order.PaymentMethod == "none" && order.PaymentStatus != "paid" && order.Stage == OrderStage.Entregue
            && !await CashConfirmedAsync(db, order.Id, ct);
        return new(received, pending, settled, available, cashToConfirm);
    }

    /// <summary>
    /// Pedido pago sendo cancelado: os ajustes ainda pendentes passam a fazer parte da devolução do cancelamento
    /// (ficam no histórico como anulados) e o que já foi devolvido é descontado. Devolve o quanto falta devolver.
    /// Quem chama salva, já dentro da trava do pedido.
    /// </summary>
    public static async Task<decimal> AbsorbForCancelAsync(FruviDbContext db, Order order, CancellationToken ct)
    {
        var note = "Incorporado à devolução do cancelamento.";
        var adjustments = await db.FinancialAdjustments.Where(a => a.OrderId == order.Id && a.Status != "void").ToListAsync(ct);
        foreach (var a in adjustments.Where(a => a.Status == "pending"))
        {
            a.Status = "void"; a.ClosedAtUtc = DateTime.UtcNow; a.ClosedBy = db.Actor; a.ClosingNote = note;
        }
        var issues = await db.FinancialIssues.Where(i => i.OrderId == order.Id && RefundKinds.Contains(i.Kind)).ToListAsync(ct);
        foreach (var i in issues.Where(i => i.Kind == "refund_requested" && i.Status == "open"))
        {
            i.Status = "resolved"; i.Resolution = note; i.ResolvedBy = db.Actor; i.ResolvedAtUtc = DateTime.UtcNow;
        }
        // o que o provedor já estornou também desconta, mesmo sem ninguém ter registrado à mão
        return Math.Max(0m, order.Total - (await Money.RefundReader.OneAsync(db, order.Id, ct)).Result.Total);
    }

    /// <summary>Confirma o dinheiro de um pedido "pagar na entrega" já entregue. Repetir não muda nada.</summary>
    public static Task<(bool Ok, string? Error)> ConfirmCashAsync(FruviDbContext db, string orderId, CancellationToken ct) =>
        OrderTransaction.RunAsync<(bool, string?)>(db, OrderTransaction.For(orderId), async () =>
        {
            var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return (false, null);
            if (order.PaymentMethod != "none" || order.PaymentStatus == "paid") return (false, "Esse pedido não é pago na entrega.");
            if (order.Stage != OrderStage.Entregue) return (false, "Confirme o dinheiro depois da entrega.");
            if (await CashConfirmedAsync(db, order.Id, ct)) return (true, null);
            PaymentService.Log(db, order, "manual", "", CashEvent, order.Total, db.Actor);
            db.ChangeReason = "dinheiro conferido";
            await db.SaveChangesAsync(ct);
            // item em falta que saiu do pedido não foi cobrado do cliente
            await Suppliers.SupplierPortal.DevolverAsync(db, order, "settled", ct);
            return (true, null);
        }, ct);

    public sealed record AddResult(FinancialAdjustment? Adjustment, string? Error, string? Code = null, Summary? Summary = null);

    public static Task<AddResult> AddAsync(FruviDbContext db, string orderId, string kind, string productId, decimal amount, string note, string requestKey, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return new AddResult(null, "Pedido não encontrado.", "not_found");
            if (requestKey.Length > 0 && await db.FinancialAdjustments.AsNoTracking().FirstOrDefaultAsync(a => a.OrderId == orderId && a.RequestKey == requestKey, ct) is { } same)
                return new AddResult(same, null);
            if (productId.Length > 0 && order.LineItems.All(i => i.ProductId != productId))
                return new AddResult(null, "Esse produto não está no pedido.", "product");
            var summary = await SummaryAsync(db, order, ct);
            if (summary.Received <= 0) return new AddResult(null, "Este pedido ainda não teve dinheiro recebido.", "not_received", summary);
            if (amount > summary.Available) return new AddResult(null, "O valor passa do que ainda pode ser devolvido neste pedido.", "over_received", summary);

            var clean = Redact.Text(note);
            var adjustment = new FinancialAdjustment
            {
                OrderId = orderId, Kind = kind, ProductId = productId, Amount = amount, Note = clean,
                CreatedBy = db.Actor, RequestKey = requestKey
            };
            db.FinancialAdjustments.Add(adjustment);
            db.ChangeReason = clean;
            await db.SaveChangesAsync(ct);
            return new AddResult(adjustment, null);
        }, ct);

    /// <summary>"settled" = o dinheiro foi devolvido por fora; "void" = lançamento errado. Só sai de "pending".</summary>
    public static async Task<bool?> CloseAsync(FruviDbContext db, int id, string status, string note, CancellationToken ct)
    {
        var orderId = await db.FinancialAdjustments.AsNoTracking().Where(a => a.Id == id).Select(a => a.OrderId).FirstOrDefaultAsync(ct);
        if (orderId is null) return null;
        return await OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var adjustment = await db.FinancialAdjustments.FirstAsync(a => a.Id == id, ct);
            await db.Entry(adjustment).ReloadAsync(ct);
            if (adjustment.Status != "pending") return false;
            adjustment.Status = status;
            adjustment.ClosedAtUtc = DateTime.UtcNow;
            adjustment.ClosedBy = db.Actor;
            adjustment.ClosingNote = Redact.Text(note);
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }
}
