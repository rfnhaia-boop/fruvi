using Fruvi.Algorithms.Profitability;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>O que um pedido que não virou venda custou para a Fruvi. Sem receita: só o que saiu e não voltou.</summary>
/// <param name="Fee">Tarifa que ficou com o provedor, já descontado o que voltou.</param>
/// <param name="Extras">Gastos que alguém confirmou neste pedido (embalagem, entrega, mercadoria perdida...).</param>
public sealed record CancelledLoss(string OrderId, DateOnly Day, string Customer, string Method, decimal Total, Amount Fee, decimal FeeCharged, decimal FeeRecovered, decimal Extras, Amount Loss, string Reason);

/// <summary>Um pedido que conta como venda, com o resultado calculado sobre o retrato do dia.</summary>
public sealed record Sale(
    Order Order, DateOnly Day, OrderEconomics Input, OrderResult Result, IReadOnlyList<OrderCostEntry> Entries,
    OrderFinancialSnapshot? Snapshot, PaymentFinancialRecord? Payment, decimal ReturnsProjected, RefundView? Refund = null, decimal FeeRecoveredLater = 0m)
{
    public bool CostKnown => Result.Cogs.Value is not null;
}

public static class FinanceReader
{
    private static readonly IProfitabilityEngine Engine = new ProfitabilityEngine();

    /// <summary>Venda valendo: não cancelada, sem cobrança em aberto e, se for na entrega, já aceita pela loja.</summary>
    public static bool IsSale(Order o) =>
        !Undone(o) && o.PaymentStatus is not ("pending" or "expired" or "cancelled")
        && !(o.PaymentMethod == "none" && o.Stage == OrderStage.Novo && o.PaymentStatus != "paid");

    /// <summary>Recusado, ou estornado antes de sair para entrega (a vaga e o estoque já voltaram): não é venda.</summary>
    public static bool Undone(Order o) =>
        o.Stage == OrderStage.Recusado || o.PaymentStatus == "refunded" && o.ReleasedAtUtc is not null && o.Stage < OrderStage.EmRota;

    /// <summary>Data da venda (pagamento ou aceite) ou, na base "delivery", a data da entrega.</summary>
    public static DateTime? SaleDate(Order o, string basis) =>
        basis == "delivery" ? o.DeliveredAtUtc : o.PaidAtUtc ?? o.AcceptedAtUtc ?? o.DeliveredAtUtc ?? o.CreatedAtUtc;

    public static async Task<List<Sale>> LoadAsync(FruviDbContext db, FinanceRanges.Range? range, string basis, CancellationToken ct)
    {
        var query = db.Orders.AsNoTracking().Include(o => o.LineItems).Where(o => o.Stage != OrderStage.Recusado);
        if (range is not null)
        {
            // folga para quem é pago ou entregue bem depois de criado; o dia exato é conferido abaixo
            var from = range.From.AddDays(-120).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var to = range.To.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(o => o.CreatedAtUtc >= from && o.CreatedAtUtc < to);
        }
        var orders = (await query.ToListAsync(ct))
            .Where(IsSale)
            .Select(o => (Order: o, Date: SaleDate(o, basis)))
            .Where(x => x.Date is not null)
            .Select(x => (x.Order, Day: FinanceRanges.Day(x.Date!.Value)))
            .Where(x => range is null || range.Contains(x.Day))
            .ToList();
        return await BuildAsync(db, orders, ct);
    }

    /// <summary>Um pedido só, mesmo que ainda não conte como venda.</summary>
    public static async Task<Sale?> OneAsync(FruviDbContext db, string orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return null;
        return (await BuildAsync(db, [(order, FinanceRanges.Day(SaleDate(order, "sale")!.Value))], ct))[0];
    }

    private static async Task<List<Sale>> BuildAsync(FruviDbContext db, List<(Order Order, DateOnly Day)> orders, CancellationToken ct)
    {
        if (orders.Count == 0) return [];
        var ids = orders.Select(x => x.Order.Id).ToList();
        var entries = (await db.OrderCostEntries.AsNoTracking().Where(e => ids.Contains(e.OrderId)).ToListAsync(ct)).ToLookup(e => e.OrderId);
        var snapshots = await db.OrderFinancialSnapshots.AsNoTracking().Where(s => ids.Contains(s.OrderId)).ToDictionaryAsync(s => s.OrderId, ct);
        var payments = (await db.PaymentFinancialRecords.AsNoTracking().Include(r => r.Components).Where(r => ids.Contains(r.OrderId)).ToListAsync(ct)).ToLookup(r => r.OrderId);
        var refunds = await RefundReader.LoadAsync(db, ids, ct);
        var feeEvents = (await db.FinancialEvents.AsNoTracking().Where(e => ids.Contains(e.OrderId) && e.Kind == FinancialEvents.FeeAdjusted).ToListAsync(ct)).ToLookup(e => e.OrderId);
        var returns = (await db.ReturnDetails.AsNoTracking().Where(r => ids.Contains(r.OrderId)).ToListAsync(ct)).ToLookup(r => r.OrderId);

        return orders.Select(x =>
        {
            var o = x.Order;
            var cost = entries[o.Id].ToList();
            var byLine = cost.ToDictionary(e => e.OrderLineItemId);
            var snapshot = snapshots.GetValueOrDefault(o.Id);
            // só a cobrança que vale para o pedido entra na conta
            var payment = payments[o.Id].FirstOrDefault(r => r.ProviderPaymentId == o.PaymentProviderId);
            var refund = refunds[o.Id];
            var refunded = refund.Result.Total;
            var requested = returns[o.Id].Where(r => r.State == "requested").Sum(r => r.Amount);
            var projected = Math.Max(0m, Math.Min(o.Total, refunded + refund.Pending + requested) - refunded);
            var done = returns[o.Id].Where(r => r.State == "done").ToList();

            // tarifa que voltou: o provedor já baixou o valor cobrado; o que alguém registrou à mão só soma se for outro dinheiro
            var lowered = Math.Max(0m, feeEvents[o.Id].Where(e => e.ProviderPaymentId == o.PaymentProviderId && e.Source != "manual").Sum(e => e.Amount));
            var byHand = done.Where(r => r.FeeRecovered > 0).Select(r => new RefundEntry("manual", r.FeeRecovered!.Value, r.ClosedAtUtc ?? r.CreatedAtUtc)).ToList();
            var feeBack = Refunds.Unify(lowered + (payment?.FeeAmount ?? o.Total), lowered > 0 ? [new("gateway", lowered, DateTime.MaxValue), .. byHand] : byHand);
            var recovered = Math.Max(0m, feeBack.Total - lowered);

            var lines = o.LineItems.OrderBy(l => l.Id).Select(l =>
            {
                var e = byLine.GetValueOrDefault(l.Id);
                return new EconomicLine(l.Id, l.NowProductId, l.NowName,
                    e?.NetRevenue ?? l.UnitPrice * l.Quantity, e?.DiscountAmount ?? 0m,
                    e?.ConfirmedUnitCost ?? e?.ExpectedUnitCost, e?.ConfirmedUnitCost is not null, e?.CostQuantity ?? l.Quantity);
            }).ToList();
            // pedido antigo, sem retrato: o desconto do pedido é rateado só para a conta fechar
            if (cost.Count == 0 && o.Discount + o.CouponDiscount > 0 && lines.Sum(l => l.Revenue) is > 0 and var subtotal)
                lines = lines.Select(l => l with
                {
                    Revenue = l.Revenue - (o.Discount + o.CouponDiscount) * l.Revenue / subtotal,
                    Discount = (o.Discount + o.CouponDiscount) * l.Revenue / subtotal
                }).ToList();

            var online = o.PaymentMethod is "pix" or "card";
            var input = new OrderEconomics
            {
                Lines = lines, DeliveryFee = o.DeliveryFee, Total = o.Total,
                ConfirmedFee = payment?.Status == "confirmed" ? payment.FeeAmount : null,
                FeePct = o.PaymentMethod switch { "pix" => snapshot?.PixFeePct, "card" => snapshot?.CardFeePct, _ => snapshot?.CashFeePct },
                Installments = online ? payment?.Installments ?? 1 : 1,
                InstallmentFeePct = snapshot?.InstallmentFeePct,
                TaxPct = snapshot?.TaxPct, TaxConfirmed = snapshot?.TaxConfirmed,
                PackagingEstimate = snapshot?.PackagingEstimate, PackagingConfirmed = snapshot?.PackagingConfirmed,
                LogisticsEstimate = snapshot?.LogisticsEstimate, LogisticsConfirmed = snapshot?.LogisticsConfirmed,
                OtherCostPerUnit = snapshot?.OtherCostPerUnit, OtherConfirmed = snapshot?.OtherConfirmed,
                Returns = refunded,
                FeeRecovered = recovered,
                GoodsRecovered = done.Sum(r => r.RecoveredValue ?? 0m)
            };
            if (Undone(o)) input = Cancelled(o.PaidAtUtc is null || !online ? input with { ConfirmedFee = 0m } : input, done.Sum(r => r.LossValue ?? 0m));
            var result = Engine.Evaluate(input);
            if (refund.Result.Review || feeBack.Review) result = Doubtful(result);
            else if (Undone(o) && !FeeIsFinal(payment, refund)) result = result with { PaymentFee = Softer(result.PaymentFee), Contribution = Softer(result.Contribution) };
            return new Sale(o, x.Day, input, result, cost, snapshot, payment, projected, refund, lowered + recovered);
        }).ToList();
    }

    private static Amount Softer(Amount a) => a.Status == Certainty.Confirmed ? a with { Status = Certainty.Estimated } : a;

    /// <summary>Há devolução para conferir: o número é o mínimo comprovado, nunca "confirmado".</summary>
    private static OrderResult Doubtful(OrderResult r)
    {
        static Amount P(Amount a) => a.Value is null ? a : a with { Status = ProfitabilityEngine.Worst(a.Status, Certainty.Partial) };
        return r with { Returns = P(r.Returns), NetRevenue = P(r.NetRevenue), GrossResult = P(r.GrossResult), Contribution = P(r.Contribution), Missing = [.. r.Missing, "conferir devolução"] };
    }

    /// <summary>
    /// Pedido desfeito: o dinheiro volta inteiro e a mercadoria volta ao estoque. Só pesa o que saiu de fato:
    /// a tarifa que ficou com o provedor e os gastos que alguém confirmou.
    /// </summary>
    private static OrderEconomics Cancelled(OrderEconomics o, decimal goodsLost) => o with
    {
        Lines = o.Lines.Select(l => l with { UnitCost = 0m, CostConfirmed = true }).ToList(),
        Returns = o.Total, GoodsRecovered = 0m, FeePct = o.ConfirmedFee is null ? null : o.FeePct,
        TaxConfirmed = o.TaxConfirmed ?? 0m, PackagingConfirmed = o.PackagingConfirmed ?? 0m, LogisticsConfirmed = o.LogisticsConfirmed ?? 0m,
        OtherConfirmed = (o.OtherConfirmed ?? 0m) + goodsLost
    };

    /// <summary>A tarifa só é definitiva se o dinheiro voltou por fora, se alguém conferiu ou se o provedor foi consultado depois do estorno.</summary>
    private static bool FeeIsFinal(PaymentFinancialRecord? payment, RefundView refund) =>
        payment is null || payment.Source == "manual"
        || refund.Pending == 0 && (refund.Entries.Where(e => e.Source == "gateway").Select(e => (DateTime?)e.AtUtc).Max() is not { } last || payment.LastCheckedAtUtc >= last);

    /// <summary>Perdas dos pedidos desfeitos no período, na data em que foram desfeitos, e tarifas de cobrança em dobro já devolvida.</summary>
    public static async Task<List<CancelledLoss>> LossesAsync(FruviDbContext db, FinanceRanges.Range? range, CancellationToken ct)
    {
        // sem cobrança e sem gasto confirmado não há perda
        var orders = (await db.Orders.AsNoTracking().Include(o => o.LineItems)
                .Where(o => (o.Stage == OrderStage.Recusado || o.PaymentStatus == "refunded")
                    && (o.PaidAtUtc != null || db.OrderFinancialSnapshots.Any(s => s.OrderId == o.Id && s.ConfirmedAtUtc != null))).ToListAsync(ct))
            .Where(Undone).Select(o => (Order: o, Day: FinanceRanges.Day(o.RejectedAtUtc ?? o.ReleasedAtUtc ?? o.PaidAtUtc ?? o.CreatedAtUtc)))
            .Where(x => range is null || range.Contains(x.Day)).ToList();
        var losses = (await BuildAsync(db, orders, ct)).Select(s =>
        {
            var online = s.Order.PaymentMethod is "pix" or "card" && s.Order.PaidAtUtc is not null;
            var fee = online ? s.Result.PaymentFee : Amount.Sure(0m);
            var extras = (s.Result.Packaging.Value ?? 0m) + (s.Result.Logistics.Value ?? 0m) + (s.Result.OtherVariable.Value ?? 0m) + (s.Result.Taxes.Value ?? 0m);
            var loss = fee.Value is null ? new Amount(extras, Certainty.Partial) : new Amount(fee.Value.Value + extras, fee.Status);
            return new CancelledLoss(s.Order.Id, s.Day, s.Order.CustomerName, s.Order.PaymentMethod, s.Order.Total, fee,
                (fee.Value ?? 0m) + s.FeeRecoveredLater, s.FeeRecoveredLater, extras, loss,
                s.Order.RejectReason is { Length: > 0 } why ? why : "Pagamento estornado antes da entrega.");
        }).Where(l => l.Loss.Value != 0m || l.Fee.Value is null).ToList();

        var twice = await db.FinancialIssues.AsNoTracking().Where(i => i.Kind == "duplicate_payment" && i.Status == "resolved" && i.ProviderPaymentId != "")
            .Join(db.Orders, i => i.OrderId, o => o.Id, (i, o) => new { Issue = i, o.CustomerName, o.PaymentMethod }).ToListAsync(ct);
        var ids = twice.Select(x => x.Issue.ProviderPaymentId).ToList();
        var records = (await db.PaymentFinancialRecords.AsNoTracking().Where(r => ids.Contains(r.ProviderPaymentId)).ToListAsync(ct)).ToLookup(r => r.ProviderPaymentId);
        foreach (var x in twice)
        {
            var day = FinanceRanges.Day(x.Issue.ResolvedAtUtc ?? x.Issue.CreatedAtUtc);
            if (range is not null && !range.Contains(day)) continue;
            var fee = records[x.Issue.ProviderPaymentId].FirstOrDefault() is { Status: "confirmed", FeeAmount: { } value } ? Amount.Sure(value) : Amount.Unknown;
            if (fee.Value == 0m) continue;
            losses.Add(new(x.Issue.OrderId, day, x.CustomerName, x.PaymentMethod, x.Issue.Amount, fee, fee.Value ?? 0m, 0m, 0m,
                fee.Value is null ? new Amount(0m, Certainty.Partial) : fee, "Cobrança em dobro devolvida."));
        }
        return losses.OrderByDescending(l => l.Day).ToList();
    }

    /// <summary>Soma das perdas. Tarifa ainda não confirmada deixa a soma parcial, nunca vira zero calado.</summary>
    public static Amount TotalLoss(IReadOnlyCollection<CancelledLoss> losses) =>
        losses.Count == 0 ? Amount.Sure(0m)
            : new Amount(ProfitabilityEngine.Cents(losses.Sum(l => l.Loss.Value ?? 0m)), losses.Select(l => l.Loss.Status).Aggregate(ProfitabilityEngine.Worst));
}
