using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class OrderEndpoints
{
    // UnitPrice continua aceito por compatibilidade com o app, mas é IGNORADO: o preço oficial vem do banco.
    public sealed record CreateOrderItemDto(string ProductId, int Quantity, decimal? UnitPrice, string? Label, string? Note);

    public sealed record CreateOrderRequest(
        string? Id,
        string? UserId,
        string? CustomerName,
        string? Address,
        string? DeliveryPlace,
        string? DeliveryWindow,
        string? Note,
        string? CouponCode,
        IReadOnlyCollection<CreateOrderItemDto>? Items,
        string? DeliveryDate = null,   // yyyy-MM-dd
        string? DeliverySlot = null,   // id ("manha") ou rótulo ("07h–09h")
        string? ZoneId = null,         // área de entrega escolhida no app
        double? Lat = null,            // alternativa: posição GPS do cliente
        double? Lng = null,
        bool? AllowEarlyDelivery = null,  // o cliente topa receber antes do dia combinado
        string? PaymentMethod = null,     // "pix" | "card" (cobranca online) | vazio = sem cobranca online
        bool? NeighborOk = null           // o cliente topa deixar com um vizinho se não estiver
    );

    public sealed record UpdateStageRequest(int? Stage);
    public sealed record RejectRequest(string? Reason);
    public sealed record SeparationRequest(IReadOnlyCollection<int>? PickedItemIds, bool? Complete);
    public sealed record DispatchRequest(bool? ConfirmEarly);
    public sealed record DeliverRequest(string? ReceivedBy, string? Where);
    public sealed record UpdateLogisticsRequest(string? DeliveryPlace, string? DeliveryWindow, bool? TimeConfirmed);
    public sealed record CreateReviewRequest(int Stars, IReadOnlyCollection<string>? Tags, string? Comment);
    public sealed record SendChatRequest(string? From, string? Text);

    private const int MaxItemsPerOrder = 80;
    private const int MaxQtyPerItem = 99;
    private static readonly Regex ClientOrderIdRegex = new("^FRV-[A-Z0-9]{3,12}$", RegexOptions.Compiled);
    private const string IdAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sem 0/O/1/I para ditar por telefone

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orders").WithTags("Orders");

        // Admin vê todos; cliente vê só os dele.
        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var query = db.Orders.AsNoTracking().Include(o => o.LineItems).Include(o => o.Review).AsQueryable();
            if (!ctx.IsFruviAdmin())
            {
                var uid = ctx.GetFruviUserId();
                query = query.Where(o => o.UserId == uid);
            }
            return Results.Ok(await query.OrderByDescending(o => o.CreatedAtUtc).Take(500).ToListAsync(ct));
        }).RequireAuthorization("Customer");

        group.MapPost("/", async (
            HttpContext ctx,
            CreateOrderRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            ILoggerFactory loggerFactory,
            IConfiguration config,
            IPaymentGateway gateway,
            CancellationToken ct) =>
        {
            var log = loggerFactory.CreateLogger("Fruvi.Orders");
            var payMethod = (req.PaymentMethod ?? string.Empty).Trim().ToLowerInvariant();
            if (payMethod.Length > 0 && payMethod != "none" && !PaymentRules.IsOnline(payMethod))
                return Results.BadRequest(new { error = "Forma de pagamento inválida." });
            var onlinePay = PaymentRules.IsOnline(payMethod);
            if (onlinePay && !gateway.IsConfigured)
                return Results.Json(new { error = "Pagamento online indisponível no momento.", code = "payment_unavailable" }, statusCode: 503);
            var items = (req.Items ?? []).Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).ToList();
            if (items.Count == 0) return Results.BadRequest(new { error = "O pedido precisa conter pelo menos um item." });
            if (items.Count > MaxItemsPerOrder) return Results.BadRequest(new { error = $"Máximo de {MaxItemsPerOrder} itens por pedido." });

            var userId = ctx.GetFruviUserId();
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null) return Results.Unauthorized();

            var productIds = items.Select(i => i.ProductId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToListAsync(ct);
            var byId = products.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

            var missing = productIds.Where(id => !byId.TryGetValue(id, out var p) || !p.Active).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Alguns itens não estão mais disponíveis. Atualize a sacola.", unavailable = missing });

            var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct);
            var cfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();

            // Dia/janela: precisa existir, estar aberta e ter vaga.
            var slotCheck = await DeliveryRules.CheckSlotAsync(db, req.DeliverySlot, req.DeliveryDate, ct);
            if (!slotCheck.Ok) return Results.UnprocessableEntity(new { error = slotCheck.Error, code = "delivery_slot" });

            // Área: zona ativa OU GPS dentro do raio. Com Delivery:RequireCoverage=true passa a ser obrigatório.
            string zoneId = string.Empty;
            if (!string.IsNullOrWhiteSpace(req.ZoneId))
            {
                var zone = await db.DeliveryZones.AsNoTracking().FirstOrDefaultAsync(z => z.Id == req.ZoneId.Trim(), ct);
                if (zone is null || !zone.Active)
                    return Results.UnprocessableEntity(new { error = "Ainda não entregamos nessa região.", code = "delivery_zone" });
                zoneId = zone.Id;
            }
            else if (req.Lat is double lat && req.Lng is double lng)
            {
                var km = DeliveryRules.DistanceKm(cfg.HubLat, cfg.HubLng, lat, lng);
                if (km > cfg.GeoRadiusKm)
                    return Results.UnprocessableEntity(new { error = $"Seu endereço fica a {km:0.#} km da base; entregamos até {cfg.GeoRadiusKm} km.", code = "delivery_zone" });
            }
            else if (config.GetValue("Delivery:RequireCoverage", false))
            {
                return Results.UnprocessableEntity(new { error = "Escolha um endereço dentro da área de entrega.", code = "delivery_zone" });
            }
            var coupons = await CouponRewards.AvailableAsync(db, userId, DateTime.UtcNow, ct);
            var priorOrders = await FirstPurchase.PriorAsync(db, userId, ct);
            campaigns = FirstPurchase.For(campaigns, priorOrders);

            // Preço oficial por linha (catálogo + campanha + porção), nunca o que o app mandou.
            var priced = items.Select(i =>
            {
                var prod = byId[i.ProductId.Trim()];
                var qty = Math.Clamp(i.Quantity, 1, MaxQtyPerItem);
                var line = pricing.ResolveLinePrice(prod, i.Label, campaigns);
                if (!line.LabelRecognized)
                    log.LogWarning("Porção não reconhecida '{Label}' para {ProductId}; cobrado como {Unit}.", i.Label, prod.Id, prod.Unit);
                if (i.UnitPrice is decimal sent && Math.Abs(sent - line.UnitPrice) > 0.05m)
                    log.LogWarning("Preço divergente em {ProductId}: app={Sent} servidor={Server}.", prod.Id, sent, line.UnitPrice);
                return (Prod: prod, Qty: qty, Line: line, Note: Truncate(i.Note, 300));
            }).ToList();

            var eval = pricing.EvaluateCart(new CartEvaluationRequest(
                priced.Select(p => new CartItemInput(p.Prod.Id, p.Qty, p.Line.UnitPrice, p.Line.Label, p.Line.FloorPrice)).ToList(),
                req.CouponCode,
                cfg,
                coupons,
                priorOrders
            ));

            var orderId = await NewOrderIdAsync(db, req.Id, ct);
            var defaultAddr = await db.UserAddresses.AsNoTracking()
                .Where(a => a.UserId == userId)
                .OrderByDescending(a => a.IsDefault)
                .FirstOrDefaultAsync(ct);

            var order = new Order
            {
                Id = orderId,
                UserId = userId,
                CustomerName = FirstNonEmpty(Truncate(req.CustomerName, 120), user.Name, "Cliente"),
                Address = FirstNonEmpty(DeliveryAddress(Truncate(req.Address, 250), defaultAddr), "Endereço a confirmar"),
                DeliveryPlace = FirstNonEmpty(Truncate(req.DeliveryPlace, 80), "Casa · Na porta"),
                DeliveryWindow = FirstNonEmpty(Truncate(req.DeliveryWindow, 80), $"{slotCheck.Date} · {slotCheck.Slot!.Label}"),
                DeliveryDate = slotCheck.Date!,
                DeliverySlotId = slotCheck.Slot!.Id,
                DeliveryZoneId = zoneId,
                Stage = OrderStage.Novo,
                AllowEarlyDelivery = req.AllowEarlyDelivery ?? false,
                NeighborOk = req.NeighborOk ?? false,
                PaymentMethod = onlinePay ? payMethod : "none",
                PaymentStatus = onlinePay ? "pending" : "none",
                PaymentExpiresAtUtc = onlinePay ? DateTime.UtcNow.AddMinutes(PaymentRules.PendingMinutes) : null,
                Subtotal = eval.Subtotal,
                Discount = eval.AutoDiscount,
                CouponDiscount = eval.CouponDiscount,
                AppliedCouponCode = eval.AppliedCouponCode,
                DeliveryFee = eval.DeliveryFee,
                Total = eval.FinalTotal,
                Note = Truncate(req.Note, 500) ?? string.Empty,
                IsLiveApp = true,
                CreatedAtUtc = DateTime.UtcNow,
                LineItems = priced.Select(p => new OrderLineItem
                {
                    OrderId = orderId,
                    ProductId = p.Prod.Id,
                    ProductName = p.Prod.Name,
                    Quantity = p.Qty,
                    UnitPrice = p.Line.UnitPrice,
                    Label = p.Line.Label,
                    Note = p.Note ?? string.Empty
                }).ToList()
            };

            if (await StockControl.TakeAsync(db, byId, order.LineItems.ToList(), ct) is { } shortOf)
            {
                var left = (shortOf.StockMilli / 1000m).ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
                var unit = shortOf.SaleMode == "kg" ? "kg" : "un";
                var message = shortOf.StockMilli > 0 ? $"Restam só {left} {unit} de {shortOf.Name}. Ajuste a sacola." : $"{shortOf.Name} acabou. Tire da sacola para continuar.";
                return Results.BadRequest(new { error = message, unavailable = new[] { shortOf.Id } });
            }

            db.Orders.Add(order);
            // Compra so conta para os algoritmos quando o pedido vale: sem cobranca online agora, com cobranca online ao confirmar o pagamento.
            if (!onlinePay) PaymentService.RecordPurchase(db, order);

            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = order.Id }, ct);
            return Results.Created($"/api/orders/{order.Id}", new
            {
                order.Id,
                order.UserId,
                order.CustomerName,
                order.Address,
                order.DeliveryPlace,
                order.DeliveryWindow,
                order.DeliveryDate,
                order.DeliverySlotId,
                order.AllowEarlyDelivery,
                order.PaymentMethod,
                order.PaymentStatus,
                order.PaymentExpiresAtUtc,
                order.Stage,
                order.Subtotal,
                order.Discount,
                order.CouponDiscount,
                order.AppliedCouponCode,
                order.DeliveryFee,
                order.Total,
                order.Note,
                order.CreatedAtUtc,
                order.LineItems,
                couponMessage = eval.CouponMessage,
                couponValid = eval.CouponValid
            });
        }).RequireAuthorization("Customer");

        group.MapPatch("/{id}/stage", async (
            string id,
            UpdateStageRequest? req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();

            if (ord.PaymentStatus == "pending")
                return Results.Conflict(new { error = "Aguardando o pagamento do cliente.", code = "payment_pending" });
            var next = req?.Stage is int explicitStage
                ? (OrderStage)Math.Clamp(explicitStage, (int)OrderStage.Recusado, (int)OrderStage.Entregue)
                : (OrderStage)Math.Min((int)OrderStage.Entregue, (int)ord.Stage + 1);

            if (next == OrderStage.EmRota && ord.Stage != OrderStage.EmRota)
            {
                var blocked = CheckDispatchAllowed(ord, confirmEarly: false);
                if (blocked is not null) return blocked;
                MarkDispatched(ord);
            }
            else if (next == OrderStage.Entregue) MarkDelivered(ord);
            else ord.Stage = next;
            if (next >= OrderStage.Separacao) ord.AcceptedAtUtc ??= DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("AdminOnly");

        group.MapPatch("/{id}/logistics", async (
            string id,
            HttpContext ctx,
            UpdateLogisticsRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null || !CanTouch(ctx, ord)) return Results.NotFound();
            if (!ctx.IsFruviAdmin() && ord.Stage >= OrderStage.EmRota)
                return Results.Conflict(new { error = "O pedido já saiu para entrega; fale com o suporte para alterar." });

            if (!string.IsNullOrWhiteSpace(req.DeliveryPlace)) ord.DeliveryPlace = Truncate(req.DeliveryPlace, 80)!;
            if (!string.IsNullOrWhiteSpace(req.DeliveryWindow)) ord.DeliveryWindow = Truncate(req.DeliveryWindow, 80)!;
            if (req.TimeConfirmed.HasValue) ord.TimeConfirmed = req.TimeConfirmed.Value;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, timeConfirmed = ord.TimeConfirmed }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("Customer");

        group.MapDelete("/{id}", async (
            string id,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            ILoggerFactory loggerFactory,
            HttpContext ctx,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).Include(o => o.Review).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            loggerFactory.CreateLogger("Fruvi.Orders").LogWarning(
                "Pedido {OrderId} (R$ {Total}) apagado por {Admin}.", ord.Id, ord.Total, ctx.User.Identity?.Name);
            if (ord.Stage != OrderStage.Entregue) await StockControl.ReturnAsync(db, ord, ct);
            if (ord.Review is not null) db.OrderReviews.Remove(ord.Review);
            if (ord.LineItems.Count > 0) db.OrderLineItems.RemoveRange(ord.LineItems);
            db.Orders.Remove(ord);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", deleted = id }, ct);
            return Results.NoContent();
        }).RequireAuthorization("AdminOnly");

        // ---- Fluxo do Desk: aceitar -> agendado -> separar -> sair -> entregue ----
        group.MapPost("/{id}/accept", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage != OrderStage.Novo)
                return Results.Conflict(new { error = "Esse pedido já foi tratado.", code = "wrong_stage", stage = (int)ord.Stage });
            if (ord.PaymentStatus == "pending")
                return Results.Conflict(new { error = "Aguardando o pagamento do cliente.", code = "payment_pending" });
            ord.Stage = OrderStage.Agendado;
            ord.AcceptedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/reject", async (string id, RejectRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var reason = Truncate(req?.Reason, 200);
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "Informe o motivo da recusa (o cliente vai ver)." });
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage is not (OrderStage.Novo or OrderStage.Agendado))
                return Results.Conflict(new { error = "Só dá para recusar pedido novo ou agendado.", code = "wrong_stage", stage = (int)ord.Stage });
            await StockControl.ReturnAsync(db, ord, ct);
            ord.Stage = OrderStage.Recusado;
            ord.RejectReason = reason;
            ord.RejectedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("AdminOnly");

        // Separação em lote: a tela fica local e manda tudo de uma vez. complete=false só salva o progresso.
        group.MapPost("/{id}/separation", async (string id, SeparationRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage == OrderStage.Novo)
                return Results.Conflict(new { error = "Aceite o pedido antes de separar.", code = "wrong_stage", stage = (int)ord.Stage });
            if (ord.Stage is OrderStage.Recusado or OrderStage.EmRota or OrderStage.Entregue)
                return Results.Conflict(new { error = "Esse pedido não está mais em separação.", code = "wrong_stage", stage = (int)ord.Stage });

            var picked = (req.PickedItemIds ?? []).ToHashSet();
            var unknown = picked.Where(pid => ord.LineItems.All(i => i.Id != pid)).ToList();
            if (unknown.Count > 0) return Results.BadRequest(new { error = "Itens que não pertencem ao pedido.", unknown });

            foreach (var item in ord.LineItems) item.Picked = picked.Contains(item.Id);
            var missing = ord.LineItems.Where(i => !i.Picked).Select(i => i.Id).ToList();
            if (req.Complete == true)
            {
                if (missing.Count > 0) return Results.BadRequest(new { error = "Ainda faltam itens para concluir a separação.", missing });
                ord.Stage = OrderStage.Conferencia;
                ord.SeparatedAtUtc = DateTime.UtcNow;
            }
            else
            {
                ord.Stage = OrderStage.Separacao;
                ord.SeparatedAtUtc = null;
            }
            ord.AcceptedAtUtc ??= DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(new { ord.Id, stage = (int)ord.Stage, picked = ord.LineItems.Count(i => i.Picked), total = ord.LineItems.Count, ord.SeparatedAtUtc });
        }).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/dispatch", async (string id, DispatchRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, ILoggerFactory lf, HttpContext ctx, CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage != OrderStage.Conferencia)
                return Results.Conflict(new { error = "Conclua a separação antes de sair para entrega.", code = "wrong_stage", stage = (int)ord.Stage });
            var blocked = CheckDispatchAllowed(ord, req?.ConfirmEarly == true);
            if (blocked is not null) return blocked;
            if (req?.ConfirmEarly == true && !ord.AllowEarlyDelivery && IsBeforePromised(ord))
                lf.CreateLogger("Fruvi.Orders").LogWarning("Pedido {OrderId} saiu antes do dia {Date} sem permissão do cliente (por {Admin}).", ord.Id, ord.DeliveryDate, ctx.User.Identity?.Name);
            MarkDispatched(ord);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/deliver", async (string id, HttpContext http, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            // corpo opcional: sem corpo (ou sem JSON) = entregue ao próprio cliente
            DeliverRequest? req = null;
            if (http.Request.HasJsonContentType() && http.Request.ContentLength is not 0)
            {
                try { req = await http.Request.ReadFromJsonAsync<DeliverRequest>(ct); } catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "Corpo inválido." }); }
            }
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage != OrderStage.EmRota)
                return Results.Conflict(new { error = "O pedido precisa estar em rota para ser marcado como entregue.", code = "wrong_stage", stage = (int)ord.Stage });
            if (string.Equals(req?.ReceivedBy, "vizinho", StringComparison.OrdinalIgnoreCase))
            {
                if (!ord.NeighborOk)
                    return Results.Conflict(new { error = "O cliente não autorizou deixar com o vizinho.", code = "neighbor_not_allowed" });
                var where = Truncate(req?.Where, 80);
                if (string.IsNullOrWhiteSpace(where))
                    return Results.BadRequest(new { error = "Anote qual casa ou apto do vizinho recebeu.", code = "neighbor_where" });
                ord.ReceivedBy = "vizinho";
                ord.ReceivedWhere = where!;
            }
            MarkDelivered(ord);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("AdminOnly");

        group.MapPatch("/{id}/pick/{productId}", async (
            string id,
            string productId,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();

            var item = ord.LineItems.FirstOrDefault(i => i.ProductId == productId);
            if (item is null) return Results.NotFound();

            item.Picked = !item.Picked;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, pickedProductId = productId, picked = item.Picked }, ct);
            return Results.Ok(item);
        }).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/pick-all", async (
            string id,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();

            foreach (var item in ord.LineItems) item.Picked = true;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, allPicked = true }, ct);
            return Results.Ok(new { id = ord.Id, picked = ord.LineItems.Count });
        }).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/confirm-received", async (
            string id,
            HttpContext ctx,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null || !CanTouch(ctx, ord)) return Results.NotFound();
            if (!ctx.IsFruviAdmin() && ord.Stage < OrderStage.EmRota)
                return Results.Conflict(new { error = "O pedido ainda não saiu para entrega." });

            MarkDelivered(ord);
            ord.ConfirmedByClient = true;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, confirmedByClient = true }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("Customer");

        group.MapPost("/{id}/review", async (
            string id,
            HttpContext ctx,
            CreateReviewRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.Review).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null || !CanTouch(ctx, ord)) return Results.NotFound();
            if (!ctx.IsFruviAdmin() && ord.Stage < OrderStage.Entregue)
                return Results.Conflict(new { error = "Avalie depois de receber o pedido." });

            var review = ord.Review ?? new OrderReview { OrderId = ord.Id };
            review.Stars = Math.Clamp(req.Stars, 1, 5);
            review.TagsCsv = req.Tags is { Count: > 0 }
                ? string.Join(",", req.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Take(10).Select(t => Truncate(t.Replace(",", " "), 40)))
                : string.Empty;
            review.Comment = Truncate(req.Comment, 1000) ?? string.Empty;
            review.CreatedAtUtc = DateTime.UtcNow;

            if (ord.Review is null) db.OrderReviews.Add(review);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "orders", id = ord.Id, reviewed = true, stars = review.Stars }, ct);
            return Results.Ok(review);
        }).RequireAuthorization("Customer");

        // Chat: cliente sempre escreve na PRÓPRIA conversa (o id da URL é ignorado para ele);
        // só o admin responde como "agent" e escolhe a conversa pelo id.
        app.MapPost("/api/conversations/{id}/messages", async (
            string id,
            HttpContext ctx,
            SendChatRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var text = Truncate(req.Text, 2000);
            if (string.IsNullOrWhiteSpace(text)) return Results.BadRequest(new { error = "Mensagem vazia." });

            var isAdmin = ctx.IsFruviAdmin();
            var asAgent = isAdmin && string.Equals(req.From, "agent", StringComparison.OrdinalIgnoreCase);
            var userId = ctx.GetFruviUserId();

            Conversation? conv;
            if (asAgent)
            {
                conv = await db.Conversations.Include(c => c.Messages).FirstOrDefaultAsync(c => c.Id == id, ct);
                if (conv is null) return Results.NotFound();
            }
            else
            {
                var ownId = OwnConversationId(userId);
                conv = await db.Conversations.Include(c => c.Messages).FirstOrDefaultAsync(c => c.Id == ownId, ct);
                if (conv is null)
                {
                    var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
                    var latestOrd = await db.Orders.AsNoTracking().Where(o => o.UserId == userId).OrderByDescending(o => o.CreatedAtUtc).FirstOrDefaultAsync(ct);
                    conv = new Conversation
                    {
                        Id = ownId,
                        UserId = userId,
                        CustomerName = FirstNonEmpty(profile?.Name, latestOrd?.CustomerName, "Cliente (App)"),
                        Address = FirstNonEmpty(latestOrd?.Address, "Endereço principal"),
                        OrderId = latestOrd?.Id ?? "SUPORTE",
                        IssueTag = "Atendimento App",
                        Status = "aberto",
                        Unread = 0
                    };
                    db.Conversations.Add(conv);
                }
            }

            var msg = new ChatMessage
            {
                ConversationId = conv.Id,
                From = asAgent ? "agent" : "client",
                Text = text,
                TimeLabel = BrazilNow().ToString("HH:mm"),
                CreatedAtUtc = DateTime.UtcNow
            };
            conv.Messages.Add(msg);
            if (asAgent) conv.Unread = 0; else { conv.Unread += 1; conv.Status = "alerta"; }

            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "chat", conversationId = conv.Id }, ct);
            return Results.Ok(msg);
        }).WithTags("Conversations").RequireAuthorization("Customer");

        app.MapPatch("/api/conversations/{id}/resolve", async (
            string id,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (conv is null) return Results.NotFound();
            conv.Status = "resolvido";
            conv.Unread = 0;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "chat", conversationId = conv.Id, status = conv.Status }, ct);
            return Results.Ok(conv);
        }).WithTags("Conversations").RequireAuthorization("AdminOnly");

        return app;
    }

    public static string OwnConversationId(string userId) => $"chat-{userId}";

    private static bool CanTouch(HttpContext ctx, Order ord)
        => ctx.IsFruviAdmin() || (ord.UserId.Length > 0 && ord.UserId == ctx.GetFruviUserId());

    private static async Task<string> NewOrderIdAsync(FruviDbContext db, string? requested, CancellationToken ct)
    {
        // Aceita o id que o app gerou (para o app continuar acompanhando o pedido), se for válido e livre.
        var wanted = requested?.Trim().ToUpperInvariant();
        if (wanted is not null && ClientOrderIdRegex.IsMatch(wanted) && !await db.Orders.AnyAsync(o => o.Id == wanted, ct))
            return wanted;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var chars = new char[6];
            for (var i = 0; i < chars.Length; i++) chars[i] = IdAlphabet[RandomNumberGenerator.GetInt32(IdAlphabet.Length)];
            var candidate = $"FRV-{new string(chars)}";
            if (!await db.Orders.AnyAsync(o => o.Id == candidate, ct)) return candidate;
        }
        return $"FRV-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
    }

    internal static string? Truncate(string? value, int max)
    {
        if (value is null) return null;
        // Texto digitado por cliente aparece no Desk: troca os caracteres que virariam HTML/codigo na tela.
        var t = value.Trim().Replace('<', '‹').Replace('>', '›').Replace('"', '”');
        return t.Length <= max ? t : t[..max];
    }

    internal static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty;

    /// <summary>O app manda so a rua. Se for o endereco salvo, o entregador precisa tambem do apto/referencia e bairro.</summary>
    public static string DeliveryAddress(string? requested, UserAddress? saved)
    {
        if (saved is null || saved.PlaceType.Length == 0
            || !(string.IsNullOrWhiteSpace(requested) || requested.Trim() == saved.Street))
            return FirstNonEmpty(requested, saved?.Street);
        var full = saved.Street;
        if (saved.Complement.Length > 0) full += $" · {saved.Complement}";
        if (saved.Neighborhood.Length > 0) full += $" · {saved.Neighborhood}";
        return full.Length <= 250 ? full : full[..250];
    }

    private static bool IsBeforePromised(Order o)
        => DateTime.TryParseExact(o.DeliveryDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
               System.Globalization.DateTimeStyles.None, out var promised) && BrazilNow().Date < promised.Date;

    // Saída antes do dia prometido só com a permissão do cliente (ou confirmação explícita do admin).
    private static IResult? CheckDispatchAllowed(Order o, bool confirmEarly)
    {
        if (IsBeforePromised(o) && !o.AllowEarlyDelivery && !confirmEarly)
            return Results.Conflict(new
            {
                error = $"O cliente pediu entrega só em {o.DeliveryDate}. Confirme para sair antes.",
                code = "early_not_allowed",
                promisedDate = o.DeliveryDate
            });
        return null;
    }

    private static void MarkDispatched(Order o)
    {
        o.EarlyDispatch = IsBeforePromised(o);
        o.Stage = OrderStage.EmRota;
        o.OutForDeliveryAtUtc ??= DateTime.UtcNow;
    }

    private static void MarkDelivered(Order o)
    {
        o.Stage = OrderStage.Entregue;
        o.DeliveredAtUtc ??= DateTime.UtcNow;
        var (timing, diff) = DeliveryRules.Timing(o.DeliveryDate, BrazilFromUtc(o.DeliveredAtUtc.Value));
        o.DeliveryTiming = timing;
        o.DeliveryDiffDays = diff;
    }

    internal static DateTime BrazilFromUtc(DateTime utc)
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")); }
        catch { return utc.AddHours(-3); }
    }


    internal static DateTime BrazilNow()
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")); }
        catch { return DateTime.UtcNow.AddHours(-3); }
    }
}
