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
        if (!string.Equals(p.ExternalReference, order.Id, StringComparison.Ordinal))
        {
            Log(db, order, gw.Name, p.ProviderId, "mismatch", p.Amount, "external_reference diferente do pedido");
            await db.SaveChangesAsync(ct);
            return "mismatch";
        }
        if (order.PaymentMethod == "pix" && order.PaymentProviderId.Length > 0 && order.PaymentProviderId != p.ProviderId)
            return "stale"; // cobranca Pix antiga: ignora

        switch (p.Status)
        {
            case "approved":
                if (order.PaymentStatus == "paid")
                {
                    // pagou por outra cobranca depois de ja estar pago (ex.: trocou de Pix para cartao e o Pix saiu mesmo assim): fica registrado para devolver
                    if (!string.IsNullOrEmpty(p.ProviderId) && order.PaymentProviderId != p.ProviderId
                        && !db.PaymentLogs.Local.Any(l => l.OrderId == order.Id && l.ProviderPaymentId == p.ProviderId && l.Event == "duplicate_payment")
                        && !await db.PaymentLogs.AnyAsync(l => l.OrderId == order.Id && l.ProviderPaymentId == p.ProviderId && l.Event == "duplicate_payment", ct))
                    {
                        Log(db, order, gw.Name, p.ProviderId, "duplicate_payment", p.Amount, "pago duas vezes: devolver o valor da cobranca extra");
                        await db.SaveChangesAsync(ct);
                    }
                    return "already_paid";
                }
                if (p.Amount + 0.005m < order.Total)
                {
                    Log(db, order, gw.Name, p.ProviderId, "mismatch", p.Amount, $"valor pago {p.Amount} menor que o pedido {order.Total}");
                    await db.SaveChangesAsync(ct);
                    return "mismatch";
                }
                var late = order.PaymentStatus == "expired" || order.Stage == OrderStage.Recusado;
                order.PaymentStatus = "paid";
                order.PaidAtUtc = DateTime.UtcNow;
                if (!string.IsNullOrEmpty(p.ProviderId)) order.PaymentProviderId = p.ProviderId;
                Log(db, order, gw.Name, p.ProviderId, late ? "paid_after_expiry" : "paid", p.Amount, late ? "pago depois de expirar: devolver o dinheiro ou reabrir o pedido" : "");
                if (!late) RecordPurchase(db, order);
                await db.SaveChangesAsync(ct);
                await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = order.Id, payment = "paid" }, ct);
                return late ? "paid_late" : "paid";
            case "refunded":
                if (order.PaymentStatus == "refunded") return "already_refunded";
                order.PaymentStatus = "refunded";
                Log(db, order, gw.Name, p.ProviderId, "refunded", p.Amount);
                await db.SaveChangesAsync(ct);
                await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = order.Id, payment = "refunded" }, ct);
                return "refunded";
            case "cancelled" or "rejected" when order.PaymentMethod == "pix" && order.PaymentStatus == "pending":
                await ExpireAsync(db, hub, order, "Pix cancelado ou recusado pelo banco.", ct);
                return "expired";
            default:
                return "pending"; // cartao recusado: o cliente pode tentar de novo no mesmo checkout
        }
    }

    public static async Task ExpireAsync(FruviDbContext db, IHubContext<FruviHub> hub, Order order, string reason, CancellationToken ct)
    {
        if (order.PaymentStatus != "pending") return;
        order.PaymentStatus = "expired";
        if (order.Stage == OrderStage.Novo)
        {
            await Fruvi.Api.Catalog.StockControl.ReturnAsync(db, order, ct);
            order.Stage = OrderStage.Recusado;
            order.RejectedAtUtc = DateTime.UtcNow;
            order.RejectReason = reason;
        }
        Log(db, order, "system", order.PaymentProviderId, "expired", order.Total, reason);
        await db.SaveChangesAsync(ct);
        await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = order.Id, payment = "expired", stage = (int)order.Stage }, ct);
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
    }
}
