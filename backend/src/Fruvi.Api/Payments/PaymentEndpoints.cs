using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

public static class PaymentEndpoints
{
    public sealed record PayRequest(string? Method);
    public sealed record ManualPaidRequest(string? Reason);
    public sealed record SimulateRequest(string OrderId, string Status, decimal? Amount);

    private static string? PublicBase(IConfiguration c) => c["App:PublicBaseUrl"]?.Trim().TrimEnd('/') is { Length: > 0 } u ? u : null;
    private static string? NotificationUrl(IConfiguration c)
        => PublicBase(c) is { } b && b.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? b + "/api/payments/webhook/mercadopago" : null;

    // O banco devolve DateTime sem "tipo"; sem marcar UTC o navegador entende como hora local e erra o fuso.
    private static DateTime? AsUtc(DateTime? d) => d is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;

    private static object View(Order o, ProviderPayment? live = null) => new
    {
        orderId = o.Id, method = o.PaymentMethod, status = o.PaymentStatus, paidAtUtc = AsUtc(o.PaidAtUtc),
        expiresAtUtc = AsUtc(o.PaymentExpiresAtUtc), stage = (int)o.Stage, rejectReason = o.RejectReason,
        pix = o.PaymentMethod == "pix" && o.PixCopyPaste.Length > 0 ? new { copyPaste = o.PixCopyPaste, qrBase64 = live?.QrBase64 } : null,
        checkoutUrl = o.PaymentMethod == "card" && o.CheckoutUrl.Length > 0 ? o.CheckoutUrl : null
    };

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        // Cria (ou devolve) a cobranca do pedido: Pix copia-e-cola/QR ou link do checkout do cartao.
        app.MapPost("/api/orders/{id}/pay", async (string id, HttpContext ctx, PayRequest? req, FruviDbContext db, IPaymentGateway gw, IConfiguration config, ILoggerFactory lf, CancellationToken ct) =>
        {
            var o = await db.Orders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (o is null || o.UserId != ctx.GetFruviUserId()) return Results.NotFound();
            if (o.PaymentStatus == "paid") return Results.Ok(View(o));
            if (o.PaymentStatus != "pending" || o.Stage != OrderStage.Novo)
                return Results.Conflict(new { error = "Esse pedido não está aguardando pagamento.", code = "not_pending" });
            if (o.PaymentExpiresAtUtc is { } exp && exp < DateTime.UtcNow)
                return Results.Conflict(new { error = "O prazo para pagar acabou. Faça um novo pedido.", code = "payment_expired" });
            if (!gw.IsConfigured) return Results.Json(new { error = "Pagamento online indisponível no momento.", code = "payment_unavailable" }, statusCode: 503);

            var method = (req?.Method ?? o.PaymentMethod).Trim().ToLowerInvariant();
            if (!PaymentRules.IsOnline(method)) return Results.BadRequest(new { error = "Forma de pagamento inválida." });
            if (method != o.PaymentMethod && (o.PaymentProviderId.Length > 0 || o.CheckoutUrl.Length > 0))
                return Results.Conflict(new { error = "A cobrança deste pedido já foi gerada em outra forma de pagamento.", code = "method_locked" });

            var email = await db.UserProfiles.AsNoTracking().Where(u => u.Id == o.UserId).Select(u => u.Email).FirstAsync(ct);
            var expires = o.PaymentExpiresAtUtc ?? DateTime.UtcNow.AddMinutes(PaymentRules.PendingMinutes);
            ProviderPayment? live = null;
            try
            {
                o.PaymentMethod = method;
                if (method == "pix")
                {
                    if (o.PixCopyPaste.Length == 0)
                    {
                        var c = await gw.CreatePixAsync(o, email, NotificationUrl(config), expires, ct);
                        o.PaymentProviderId = c.ProviderId; o.PixCopyPaste = c.CopyPaste;
                        PaymentService.Log(db, o, gw.Name, c.ProviderId, "created", o.Total, "pix");
                        live = new ProviderPayment(c.ProviderId, "pending", o.Id, o.Total, c.CopyPaste, c.QrBase64);
                    }
                    else live = await gw.GetPaymentAsync(o.PaymentProviderId, ct);
                }
                else if (o.CheckoutUrl.Length == 0)
                {
                    var back = (PublicBase(config) ?? "http://localhost:5181") + "/?pedido=" + Uri.EscapeDataString(o.Id);
                    var c = await gw.CreateCheckoutAsync(o, email, NotificationUrl(config), back, expires, ct);
                    o.PaymentProviderId = c.ProviderId; o.CheckoutUrl = c.Url;
                    PaymentService.Log(db, o, gw.Name, c.ProviderId, "created", o.Total, "card");
                }
                o.PaymentExpiresAtUtc = expires;
                await db.SaveChangesAsync(ct);
            }
            catch (PaymentGatewayException ex)
            {
                lf.CreateLogger("Fruvi.Payments").LogWarning("Cobranca do pedido {Order} falhou: {Erro}", o.Id, ex.Message);
                return Results.Json(new { error = "Não foi possível gerar a cobrança agora. Tente de novo em instantes.", code = "gateway_error" }, statusCode: 502);
            }
            return Results.Ok(View(o, live));
        }).RequireAuthorization("Customer").RequireRateLimiting("pay");

        // Situacao do pagamento (o app consulta enquanto o cliente paga). Se o webhook atrasar, confere direto no provedor.
        app.MapGet("/api/orders/{id}/payment", async (string id, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct) =>
        {
            var o = await db.Orders.Include(x => x.LineItems).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (o is null || !(ctx.IsFruviAdmin() || (o.UserId.Length > 0 && o.UserId == ctx.GetFruviUserId()))) return Results.NotFound();
            ProviderPayment? live = null;
            if (o.PaymentStatus == "pending" && o.PaymentProviderId.Length > 0)
            {
                try
                {
                    live = await PaymentService.CheckAsync(gw, o, ct);
                    if (live is not null) await PaymentService.ApplyAsync(db, hub, gw, o, live, ct);
                }
                catch (PaymentGatewayException ex) { lf.CreateLogger("Fruvi.Payments").LogWarning("Consulta do pedido {Order} falhou: {Erro}", o.Id, ex.Message); }
            }
            if (o.PaymentStatus == "pending" && o.PaymentExpiresAtUtc is { } e && e < DateTime.UtcNow)
                await PaymentService.ExpireAsync(db, hub, o, "Pagamento não confirmado em 30 minutos.", ct);
            return Results.Ok(View(o, live));
        }).RequireAuthorization("Customer");

        // Webhook do Mercado Pago: assinatura obrigatoria; o corpo NAO e confiavel, so serve para achar o id, que e conferido na API deles.
        app.MapPost("/api/payments/webhook/mercadopago", async (HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct) =>
        {
            var log = lf.CreateLogger("Fruvi.Payments");
            var q = ctx.Request.Query;
            var type = (string?)q["type"] ?? (string?)q["topic"];
            var dataId = (string?)q["data.id"] ?? (string?)q["id"];
            if (string.IsNullOrEmpty(dataId) && ctx.Request.ContentLength is > 0 and < 4096)
            {
                try
                {
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ct);
                    var r = doc.RootElement;
                    type ??= r.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (r.TryGetProperty("data", out var d) && d.TryGetProperty("id", out var i)) dataId = i.ToString();
                }
                catch { /* corpo invalido */ }
            }
            if (!gw.VerifyWebhook(dataId, ctx.Request.Headers["x-signature"], ctx.Request.Headers["x-request-id"]))
            {
                log.LogWarning("Webhook de pagamento com assinatura invalida (IP {Ip}).", ctx.Connection.RemoteIpAddress);
                return Results.Unauthorized();
            }
            if (type is not ("order" or "payment") || string.IsNullOrEmpty(dataId)) return Results.Ok(new { ignored = true });

            ProviderPayment? p;
            try { p = await gw.GetPaymentAsync(dataId, ct); }
            catch (PaymentGatewayException) { return Results.StatusCode(502); } // o provedor tenta de novo
            if (p is null || string.IsNullOrEmpty(p.ExternalReference)) return Results.Ok(new { ignored = true });

            var o = await db.Orders.Include(x => x.LineItems).FirstOrDefaultAsync(x => x.Id == p.ExternalReference, ct);
            if (o is null) return Results.Ok(new { ignored = true });
            var outcome = await PaymentService.ApplyAsync(db, hub, gw, o, p, ct);
            return Results.Ok(new { outcome });
        }).AllowAnonymous().RequireRateLimiting("webhook");

        // Admin: dinheiro/transferencia fora do sistema. Fica registrado quem marcou e por que.
        app.MapPost("/api/orders/{id}/payment/mark-paid", async (string id, HttpContext ctx, ManualPaidRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var reason = req?.Reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason) || reason.Length < 3) return Results.BadRequest(new { error = "Informe como o pagamento foi recebido." });
            var o = await db.Orders.Include(x => x.LineItems).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (o is null) return Results.NotFound();
            if (o.PaymentStatus != "pending") return Results.Conflict(new { error = "Esse pedido não está aguardando pagamento.", code = "not_pending" });
            o.PaymentStatus = "paid"; o.PaidAtUtc = DateTime.UtcNow;
            PaymentService.Log(db, o, "manual", "", "manual_paid", o.Total, $"{ctx.User.Identity?.Name}: {reason}");
            PaymentService.RecordPurchase(db, o);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = o.Id, payment = "paid" }, ct);
            return Results.Ok(View(o));
        }).RequireAuthorization("AdminOnly");

        app.MapGet("/api/orders/{id}/payment-log", async (string id, FruviDbContext db, CancellationToken ct)
            => Results.Ok(await db.PaymentLogs.AsNoTracking().Where(l => l.OrderId == id).OrderBy(l => l.Id).ToListAsync(ct))).RequireAuthorization("AdminOnly");

        app.MapGet("/api/payments/status", (IPaymentGateway gw, IConfiguration config) => Results.Ok(new
        {
            provider = gw.Name, configured = gw.IsConfigured, simulated = gw.IsFake,
            webhookSecretSet = !string.IsNullOrWhiteSpace(config["MercadoPago:WebhookSecret"]),
            webhookUrl = NotificationUrl(config), pendingMinutes = PaymentRules.PendingMinutes
        })).RequireAuthorization("AdminOnly");

        // So em desenvolvimento com o gateway de mentira: simula o banco confirmando (passa pelo mesmo caminho do webhook).
        app.MapPost("/api/payments/dev/simulate", async (SimulateRequest req, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!env.IsDevelopment() || gw is not FakePaymentGateway fake) return Results.NotFound();
            var o = await db.Orders.Include(x => x.LineItems).FirstOrDefaultAsync(x => x.Id == req.OrderId, ct);
            if (o is null || o.PaymentProviderId.Length == 0) return Results.NotFound();
            // cartao: o provedor tem um id de pagamento proprio; no fake reaproveitamos o id da cobranca
            fake.Set(o.PaymentProviderId, req.Status, req.Amount);
            var p = await fake.GetPaymentAsync(o.PaymentProviderId, ct);
            return Results.Ok(new { outcome = await PaymentService.ApplyAsync(db, hub, gw, o, p!, ct) });
        }).RequireAuthorization("AdminOnly");

        return app;
    }
}
