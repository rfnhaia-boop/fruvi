using System.Globalization;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>Grava os fatos financeiros uma única vez cada. Quem chama já está na trava do pedido e salva.</summary>
public static class FinancialEvents
{
    public const string GatewayRefund = "gateway_refund", FeeAdjusted = "fee_adjusted";

    private static string N(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>O provedor diz quanto já estornou no total: registra só o que ainda não estava registrado.</summary>
    public static async Task RefundAsync(FruviDbContext db, string orderId, string paymentId, decimal cumulative, string source, CancellationToken ct)
    {
        if (cumulative <= 0 || paymentId.Length == 0) return;
        var known = (await db.FinancialEvents.AsNoTracking().Where(e => e.OrderId == orderId && e.ProviderPaymentId == paymentId && e.Kind == GatewayRefund).Select(e => e.Amount).ToListAsync(ct)).Sum()
            + db.FinancialEvents.Local.Where(e => e.Id == 0 && e.OrderId == orderId && e.ProviderPaymentId == paymentId && e.Kind == GatewayRefund).Sum(e => e.Amount);
        if (cumulative <= known) return;
        Add(db, orderId, paymentId, GatewayRefund, cumulative - known, source, $"refund:{paymentId}:{N(cumulative)}", "Estorno informado pelo provedor.");
    }

    /// <summary>A tarifa confirmada mudou depois: o valor antigo fica contado aqui, nunca é perdido.</summary>
    public static async Task FeeAsync(FruviDbContext db, string orderId, string paymentId, decimal before, decimal after, string source, string note, CancellationToken ct)
    {
        if (before == after) return;
        var turn = await db.FinancialEvents.CountAsync(e => e.OrderId == orderId && e.ProviderPaymentId == paymentId && e.Kind == FeeAdjusted, ct);
        Add(db, orderId, paymentId, FeeAdjusted, before - after, source, $"fee:{paymentId}:{turn}", $"Tarifa de {N(before)} passou a {N(after)}. {note}".Trim());
    }

    public static void Add(FruviDbContext db, string orderId, string paymentId, string kind, decimal amount, string source, string key, string note) =>
        db.FinancialEvents.Add(new FinancialEvent
        {
            OrderId = orderId, ProviderPaymentId = paymentId, Kind = kind, Amount = amount, Source = source, Key = key,
            CreatedBy = db.Actor, Note = note.Length > 300 ? note[..300] : note
        });
}

/// <param name="Pending">Ainda prometido ao cliente e não devolvido.</param>
/// <param name="PendingIds">Ajustes em aberto com o mesmo valor de um estorno que o provedor já fez.</param>
public sealed record RefundView(string OrderId, decimal OrderTotal, RefundResult Result, decimal Pending, IReadOnlyList<RefundEntry> Entries, IReadOnlyList<int> PendingIds, string? Decision)
{
    public decimal Gateway => Entries.Where(e => e.Source == "gateway").Sum(e => e.Amount);
    public decimal Manual => Entries.Where(e => e.Source != "gateway").Sum(e => e.Amount);
    public bool NeedsPerson => Result.Review || PendingIds.Count > 0;
    /// <summary>A decisão vale para estes valores; chegando dinheiro novo, pergunta de novo.</summary>
    public string DecisionKey => string.Create(CultureInfo.InvariantCulture, $"decision:{OrderId}:{Gateway:0.00}:{Manual:0.00}:");
}

/// <summary>Junta tudo o que diz que dinheiro voltou para o cliente, com a origem de cada registro.</summary>
public static class RefundReader
{
    private static readonly string[] Kinds = ["cancelled_paid", "late_payment", "refund_partial", "refund_done"];

    public static async Task<RefundView> OneAsync(FruviDbContext db, string orderId, CancellationToken ct) =>
        (await LoadAsync(db, [orderId], ct)).GetValueOrDefault(orderId) ?? new RefundView(orderId, 0m, Refunds.Unify(0m, []), 0m, [], [], null);

    /// <param name="only">Pedidos a ler; nulo = todos que têm alguma devolução.</param>
    public static async Task<Dictionary<string, RefundView>> LoadAsync(FruviDbContext db, IReadOnlyCollection<string>? only, CancellationToken ct)
    {
        var all = only is null;
        var ids = only?.ToList() ?? [];
        var issues = (await db.FinancialIssues.AsNoTracking().Where(i => Kinds.Contains(i.Kind) && (all || ids.Contains(i.OrderId))).ToListAsync(ct)).ToLookup(i => i.OrderId);
        var adjustments = (await db.FinancialAdjustments.AsNoTracking().Where(a => (a.Status == "settled" || a.Status == "pending") && (all || ids.Contains(a.OrderId))).ToListAsync(ct)).ToLookup(a => a.OrderId);
        var records = (await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.RefundedAmount > 0 && (all || ids.Contains(r.OrderId))).ToListAsync(ct)).ToLookup(r => r.OrderId);
        var events = (await db.FinancialEvents.AsNoTracking().Where(e => e.Kind != FinancialEvents.FeeAdjusted && (all || ids.Contains(e.OrderId))).OrderBy(e => e.Id).ToListAsync(ct)).ToLookup(e => e.OrderId);
        if (all)
        {
            var refunded = await db.Orders.AsNoTracking().Where(o => o.PaymentStatus == "refunded").Select(o => o.Id).ToListAsync(ct);
            ids = issues.Select(g => g.Key).Concat(adjustments.Select(g => g.Key)).Concat(records.Select(g => g.Key)).Concat(refunded).Distinct().ToList();
        }
        var orders = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id))
            .Select(o => new { o.Id, o.Total, o.Stage, o.PaymentStatus, o.PaymentProviderId, o.PaidAtUtc, o.CreatedAtUtc }).ToListAsync(ct);

        return orders.ToDictionary(o => o.Id, o =>
        {
            var entries = new List<RefundEntry>();
            // devolução parcial só existe registrada por uma pessoa; o parcial do provedor chega pela conciliação
            // provedor: aviso, conciliação e situação do pedido falam do mesmo acumulado, então vale o maior
            var told = issues[o.Id].Where(i => i.Kind == "refund_done" && i.ProviderPaymentId.Length > 0).ToList();
            var record = records[o.Id].FirstOrDefault(r => r.ProviderPaymentId == o.PaymentProviderId);
            var steps = events[o.Id].Where(e => e.Kind == FinancialEvents.GatewayRefund && e.ProviderPaymentId == o.PaymentProviderId).ToList();
            var gateway = Math.Min(o.Total, new[] { told.Sum(i => i.Amount), record?.RefundedAmount ?? 0m, steps.Sum(e => e.Amount), o.PaymentStatus == "refunded" ? o.Total : 0m }.Max());
            var left = gateway;
            foreach (var e in steps)
            {
                var amount = Math.Min(left, e.Amount);
                if (amount > 0) entries.Add(new("gateway", amount, e.AtUtc, Label: "Estorno pelo provedor"));
                left -= amount;
            }
            // cobrança anterior a este registro de eventos: a data é a do aviso que existir
            if (left > 0) entries.Add(new("gateway", left, told.FirstOrDefault()?.CreatedAtUtc ?? record?.UpdatedAtUtc ?? o.PaidAtUtc ?? o.CreatedAtUtc, Label: "Estorno pelo provedor"));

            entries.AddRange(adjustments[o.Id].Where(a => a.Status == "settled").Select(a => new RefundEntry("manual", a.Amount, a.ClosedAtUtc ?? a.CreatedAtUtc, Label: "Ajuste devolvido")));
            var pending = adjustments[o.Id].Where(a => a.Status == "pending").Sum(a => a.Amount);
            foreach (var i in issues[o.Id].Except(told))
                if (i.Kind is "refund_partial" or "refund_done") entries.Add(new("manual", i.Amount, i.CreatedAtUtc, Label: "Devolução registrada à mão"));
                else if (i.Status != "resolved") pending += i.Amount;
                // pago fora do prazo pode ter sido resolvido reabrindo o pedido: aí o dinheiro ficou
                else if (i.Kind == "cancelled_paid" || o.Stage == OrderStage.Recusado)
                    entries.Add(new("cancel", i.Amount, i.ResolvedAtUtc ?? i.CreatedAtUtc, i.CreatedAtUtc, "Devolução do cancelamento"));

            var draft = new RefundView(o.Id, o.Total, Refunds.Unify(o.Total, entries), pending, entries, [], null);
            var decision = events[o.Id].LastOrDefault(e => e.Kind is "refund_same" or "refund_apart" && e.Key.StartsWith(draft.DecisionKey, StringComparison.Ordinal))?.Kind;
            var result = decision is null ? draft.Result : Refunds.Unify(o.Total, entries, decision == "refund_same" ? Refunds.Same : Refunds.Apart);

            // "devolver R$ 10" ainda aberto e o provedor já estornou R$ 10: provavelmente é a mesma devolução
            var open = adjustments[o.Id].Where(a => a.Status == "pending").Select(a => (a.Id, Entry: new RefundEntry("manual", a.Amount, a.CreatedAtUtc))).ToList();
            var alone = decision is null && open.Count > 0 && entries.All(e => e.Source == "gateway")
                ? Refunds.Subset(open.Where(x => entries.Any(e => e.AtUtc >= x.Entry.AtUtc)).Select(x => x.Entry).ToList(), gateway) : null;
            return draft with
            {
                Result = result, Decision = decision, Pending = Math.Min(pending, o.Total - result.Total),
                PendingIds = alone is null ? [] : open.Where(x => alone.Contains(x.Entry)).Select(x => x.Id).ToList()
            };
        });
    }

    /// <summary>Alguém conferiu e diz se é o mesmo dinheiro. Fica gravado; a decisão anterior não é apagada.</summary>
    public static Task<string?> DecideAsync(FruviDbContext db, string orderId, bool same, string note, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var view = await OneAsync(db, orderId, ct);
            if (view.Entries.All(e => e.Source != "gateway") || view.Entries.All(e => e.Source == "gateway") && view.PendingIds.Count == 0)
                return "Não há o que comparar neste pedido.";
            if (view.PendingIds.Count > 0 && same)
                foreach (var id in view.PendingIds) await Adjustments.CloseAsync(db, id, "settled", note, ct);
            var after = same && view.PendingIds.Count > 0 ? await OneAsync(db, orderId, ct) : view;
            var turn = await db.FinancialEvents.CountAsync(e => e.OrderId == orderId && e.Key.StartsWith(after.DecisionKey), ct);
            FinancialEvents.Add(db, orderId, "", same ? "refund_same" : "refund_apart", Math.Min(after.Gateway, after.Manual), "manual", after.DecisionKey + turn, note);
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
}
