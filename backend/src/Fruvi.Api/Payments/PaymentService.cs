using Fruvi.Api.Orders;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

public static class PaymentRules
{
    public const int PendingMinutes = 30;
    public static bool IsOnline(string? method) => method is "pix" or "card";
    public const int MaxCardTries = 5;

    /// <summary>Motivo da recusa em palavras de gente.</summary>
    public static string CardRefusal(string detail)
    {
        var d = (detail ?? "").ToLowerInvariant();
        if (d.Contains("insufficient")) return "O cartão está sem limite para essa compra.";
        if (d.Contains("security_code") || d.Contains("cvv")) return "Confira o código de segurança (CVV).";
        if (d.Contains("date") || d.Contains("expired_card")) return "Confira a validade do cartão.";
        return "Seu banco recusou o cartão.";
    }
}

public static class PaymentService
{
    public static void Log(FruviDbContext db, Order o, string provider, string providerId, string ev, decimal amount, string note = "")
        => db.PaymentLogs.Add(new PaymentLog { OrderId = o.Id, Provider = provider, ProviderPaymentId = providerId, Event = ev, Amount = amount, Note = note.Length > 300 ? note[..300] : note, AtUtc = DateTime.UtcNow });

    /// <summary>Sinais de compra para os algoritmos: so existem depois que o pedido esta valendo (pago ou sem cobranca online).</summary>
    public static void RecordPurchase(FruviDbContext db, Order order)
    {
        var now = DateTime.UtcNow;
        foreach (var l in order.LineItems)
        {
            db.InteractionEvents.Add(new UserInteractionEvent
            {
                UserId = order.UserId, ProductId = l.ProductId, EventType = InteractionEventType.Purchase,
                NumericWeight = l.Quantity, QueryOrContext = order.Id, OccurredAtUtc = now
            });
            db.ShopEvents.Add(new ShopEvent
            {
                SessionId = "order:" + order.Id, UserId = order.UserId, EventType = ShopEventRules.Purchase,
                ProductId = l.ProductId, Quantity = l.Quantity, Value = Math.Round(l.UnitPrice * l.Quantity, 2),
                OccurredAtUtc = now, ReceivedAtUtc = now
            });
        }
    }

    /// <summary>Pergunta ao provedor como esta a cobranca, sem depender do aviso (webhook).</summary>
    public static Task<ProviderPayment?> CheckAsync(IPaymentGateway gw, Order o, CancellationToken ct)
        => o.PaymentMethod == "pix" || o.PaymentProviderId.StartsWith("ORD", StringComparison.Ordinal)
            ? gw.GetPaymentAsync(o.PaymentProviderId, ct) : gw.FindApprovedAsync(o.Id, ct);

    /// <summary>Aplica o que o provedor informou. Idempotente: repetir o mesmo webhook nao muda nada.</summary>
    public static async Task<string> ApplyAsync(FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, Order order, ProviderPayment p, CancellationToken ct)
    {
        // Trava do pedido + releitura: webhook, consulta e varredor podem chegar juntos.
        string? notify = null;
        var freed = false;
        var outcome = await OrderTransaction.RunAsync(db, OrderTransaction.For(order.Id), async () =>
        {
            (notify, freed) = (null, false);
            await db.Entry(order).ReloadAsync(ct);
            if (!string.Equals(p.ExternalReference, order.Id, StringComparison.Ordinal))
            {
                Log(db, order, gw.Name, p.ProviderId, "mismatch", p.Amount, "external_reference diferente do pedido");
                await Finance.OpenAsync(db, order, "amount_mismatch", p.Amount, p.ProviderId, "Cobrança que aponta para outro pedido.", ct);
                await db.SaveChangesAsync(ct);
                return "mismatch";
            }
            if (order.PaymentMethod == "pix" && order.PaymentProviderId.Length > 0 && order.PaymentProviderId != p.ProviderId && p.Status != "approved")
                return "stale"; // cobranca Pix antiga sem dinheiro: ignora

            switch (p.Status)
            {
                case "approved":
                    var sameCharge = order.PaymentProviderId.Length == 0 || order.PaymentProviderId == p.ProviderId;
                    if (order.PaymentStatus == "paid" || (order.PaymentMethod == "pix" && !sameCharge))
                    {
                        // dinheiro que entrou por outra cobranca: fica para devolver ou conferir
                        if (!string.IsNullOrEmpty(p.ProviderId) && order.PaymentProviderId != p.ProviderId)
                        {
                            var twice = order.PaymentStatus == "paid";
                            if (!await db.PaymentLogs.AnyAsync(l => l.OrderId == order.Id && l.ProviderPaymentId == p.ProviderId && l.Event == "duplicate_payment", ct))
                                Log(db, order, gw.Name, p.ProviderId, "duplicate_payment", p.Amount, twice ? "pago duas vezes: devolver o valor da cobranca extra" : "pago numa cobranca que tinha sido trocada");
                            await Finance.OpenAsync(db, order, twice ? "duplicate_payment" : "under_review", p.Amount, p.ProviderId, twice ? "Pago duas vezes: devolver a cobrança extra." : "Pago num Pix antigo: conferir.", ct);
                            await db.SaveChangesAsync(ct);
                        }
                        return order.PaymentStatus == "paid" ? "already_paid" : "stale";
                    }
                    if (p.Amount + 0.005m < order.Total)
                    {
                        Log(db, order, gw.Name, p.ProviderId, "mismatch", p.Amount, $"valor pago {p.Amount} menor que o pedido {order.Total}");
                        await Finance.OpenAsync(db, order, "amount_mismatch", p.Amount, p.ProviderId, $"Pago {p.Amount}, pedido {order.Total}.", ct);
                        await db.SaveChangesAsync(ct);
                        return "mismatch";
                    }
                    var late = order.PaymentStatus is "expired" or "cancelled" || order.Stage == OrderStage.Recusado;
                    order.PaymentStatus = "paid";
                    order.PaidAtUtc = DateTime.UtcNow;
                    if (!string.IsNullOrEmpty(p.ProviderId)) order.PaymentProviderId = p.ProviderId;
                    Log(db, order, gw.Name, p.ProviderId, late ? "paid_after_expiry" : "paid", p.Amount, late ? "pago depois de expirar: devolver o dinheiro ou reabrir o pedido" : "");
                    if (late) await Finance.OpenAsync(db, order, "late_payment", p.Amount, p.ProviderId, "Pago depois de vencido ou cancelado: a vaga já foi liberada.", ct);
                    else RecordPurchase(db, order);
                    await db.SaveChangesAsync(ct);
                    if (!late) await Suppliers.SupplierPortal.DevolverAsync(db, order, "pending", ct);
                    notify = "paid";
                    return late ? "paid_late" : "paid";
                case "refunded":
                    if (order.PaymentStatus == "refunded") return "already_refunded";
                    order.PaymentStatus = "refunded";
                    Log(db, order, gw.Name, p.ProviderId, "refunded", p.Amount);
                    await Finance.OpenAsync(db, order, "refund_done", p.Amount, p.ProviderId, "O provedor informou estorno.", ct);
                    await Money.FinancialEvents.RefundAsync(db, order.Id, p.ProviderId, p.Amount, gw.IsFake ? "simulated" : "provider", ct);
                    // a tarifa pode voltar junto: confere de novo mesmo que já estivesse tudo liberado
                    foreach (var record in await db.PaymentFinancialRecords.Where(r => r.ProviderPaymentId == p.ProviderId && r.OrderId == order.Id && r.Source != "manual").ToListAsync(ct))
                        (record.NextAttemptAtUtc, record.Attempts, record.Version) = (DateTime.UtcNow, 0, record.Version + 1);
                    if (order.Stage < OrderStage.EmRota && order.Stage != OrderStage.Recusado)
                    {
                        // sem isto o pedido devolvido continuava em "Novos", pronto para alguém separar
                        freed = await Reservations.ReleaseAsync(db, order, ct);
                        order.Stage = OrderStage.Recusado;
                        order.RejectReason = "Pagamento devolvido.";
                        order.RejectedAtUtc = DateTime.UtcNow;
                        db.ChangeReason = "pagamento estornado";
                    }
                    await db.SaveChangesAsync(ct);
                    notify = "refunded";
                    return "refunded";
                case "cancelled" or "rejected" when order.PaymentMethod == "pix" && order.PaymentStatus == "pending":
                    (notify, freed) = (await ExpireLockedAsync(db, order, "Pix cancelado ou recusado pelo banco.", ct) ? "expired" : null, true);
                    return "expired";
                default:
                    return "pending"; // cartao recusado: o cliente pode tentar de novo no mesmo checkout
            }
        }, ct);
        if (notify is not null) await hub.PrivateChangedAsync(order.UserId, new { area = "orders", id = order.Id, payment = notify, stage = (int)order.Stage }, ct);
        if (freed) await hub.StockChangedAsync(ct);
        return outcome;
    }

    public static async Task ExpireAsync(FruviDbContext db, IHubContext<FruviHub> hub, Order order, string reason, CancellationToken ct)
    {
        var expired = await OrderTransaction.RunAsync(db, OrderTransaction.For(order.Id), async () =>
        {
            await db.Entry(order).ReloadAsync(ct);
            return await ExpireLockedAsync(db, order, reason, ct);
        }, ct);
        if (!expired) return;
        await hub.PrivateChangedAsync(order.UserId, new { area = "orders", id = order.Id, payment = "expired", stage = (int)order.Stage }, ct);
        await hub.StockChangedAsync(ct);
    }

    private static async Task<bool> ExpireLockedAsync(FruviDbContext db, Order order, string reason, CancellationToken ct)
    {
        if (order.PaymentStatus != "pending") return false;
        order.PaymentStatus = "expired";
        if (order.Stage == OrderStage.Novo)
        {
            await Reservations.ReleaseAsync(db, order, ct);
            order.Stage = OrderStage.Recusado;
            order.RejectedAtUtc = DateTime.UtcNow;
            order.RejectReason = reason;
        }
        db.ChangeReason = reason;
        Log(db, order, "system", order.PaymentProviderId, "expired", order.Total, reason);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Varre pedidos com pagamento pendente vencido: confere uma ultima vez no provedor e, se nao pagou, cancela e libera a vaga.</summary>
public sealed class PendingPaymentSweeper(IServiceScopeFactory scopes, IPaymentGateway gw, ILogger<PendingPaymentSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), stop); await SweepAsync(stop); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogError(ex, "Falha ao varrer pagamentos pendentes."); }
        }
    }

    public async Task SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var hub = scope.ServiceProvider.GetRequiredService<IHubContext<FruviHub>>();
        var now = DateTime.UtcNow;
        var due = await db.Orders.Include(o => o.LineItems)
            .Where(o => o.PaymentStatus == "pending" && o.PaymentExpiresAtUtc != null && o.PaymentExpiresAtUtc < now)
            .Take(50).ToListAsync(ct);
        foreach (var o in due)
        {
            if (o.PaymentProviderId.Length > 0)
            {
                try
                {
                    var p = await PaymentService.CheckAsync(gw, o, ct);
                    if (p is not null && p.Status == "approved") { await PaymentService.ApplyAsync(db, hub, gw, o, p, ct); continue; }
                }
                catch (Exception ex) { log.LogWarning(ex, "Nao deu para conferir {Order} no provedor; expira mesmo assim.", o.Id); }
            }
            await PaymentService.ExpireAsync(db, hub, o, "Pagamento não confirmado em 30 minutos.", ct);
        }
        await ExpireUnacceptedCashAsync(db, hub, now, ct);
    }

    /// <summary>"Pagar na entrega" que a equipe não aceitou no prazo configurado (0 = sem prazo): cancela e devolve vaga e estoque.</summary>
    public static async Task ExpireUnacceptedCashAsync(FruviDbContext db, IHubContext<FruviHub> hub, DateTime now, CancellationToken ct)
    {
        var hours = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).Select(x => x.CashAcceptHours).FirstOrDefaultAsync(ct);
        if (hours <= 0) return;
        var limit = now.AddHours(-hours);
        var late = await db.Orders.Where(o => o.PaymentMethod == "none" && o.Stage == OrderStage.Novo && o.ReleasedAtUtc == null && o.CreatedAtUtc < limit)
            .Select(o => o.Id).Take(50).ToListAsync(ct);
        foreach (var id in late)
        {
            var owner = await OrderTransaction.RunAsync(db, OrderTransaction.For(id), async () =>
            {
                var order = await db.Orders.Include(o => o.LineItems).FirstAsync(o => o.Id == id, ct);
                if (order.Stage != OrderStage.Novo || order.ReleasedAtUtc != null) return null;
                await Reservations.CancelAsync(db, order, "A loja não confirmou o pedido no prazo.", ct);
                await db.SaveChangesAsync(ct);
                return order.UserId;
            }, ct);
            if (owner is null) continue;
            await hub.PrivateChangedAsync(owner, new { area = "orders", id }, ct);
            await hub.StockChangedAsync(ct);
        }
    }
}
