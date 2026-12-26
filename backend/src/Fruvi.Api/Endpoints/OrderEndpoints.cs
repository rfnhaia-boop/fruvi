using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Orders;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Api.Money;
using Fruvi.Api.Payments;
using Fruvi.Api.Suppliers;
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
        bool? NeighborOk = null,          // o cliente topa deixar com um vizinho se não estiver
        string? RequestKey = null,        // código da tentativa: reenvio devolve o mesmo pedido
        decimal? ExpectedTotal = null     // total que o cliente viu: se o servidor cobrar mais, pede confirmação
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

    /// <summary>Cancela (se couber) e, se pedido, arquiva. Nulo = deu certo.</summary>
    private static async Task<IResult?> CloseAsync(string id, string? reasonText, bool archive, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct)
    {
        var reason = Truncate(reasonText, 200);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length < 3)
            return Results.BadRequest(new { error = "Informe o motivo.", code = "reason_required" });

        var pixToCancel = "";
        string userId = "";
        var problem = await OrderTransaction.RunAsync<IResult?>(db, OrderTransaction.For(id), async () =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            await db.Entry(ord).ReloadAsync(ct);
            userId = ord.UserId;
            var open = ord.Stage is not (OrderStage.Entregue or OrderStage.Recusado);
            if (!archive && !open)
                return Results.Conflict(new { error = "Esse pedido já foi entregue ou cancelado.", code = "wrong_stage", stage = (int)ord.Stage });
            if (open)
            {
                if (ord.PaymentStatus == "pending" && ord.PaymentMethod == "pix") pixToCancel = ord.PaymentProviderId;
                await Reservations.CancelAsync(db, ord, reason, ct);
            }
            if (archive) { ord.ArchivedAtUtc ??= DateTime.UtcNow; db.ChangeReason = reason; }
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        if (problem is not null) return problem;

        // fora da transação: se o banco não responder, o Pix vence sozinho e um pagamento tardio vira pendência
        if (pixToCancel.Length > 0)
        {
            try { await gw.CancelAsync(pixToCancel, ct); }
            catch (Exception ex) when (ex is PaymentGatewayException or HttpRequestException or TaskCanceledException)
            {
                lf.CreateLogger("Fruvi.Orders").LogWarning("Pix do pedido {OrderId} não foi cancelado no banco: {Erro}", id, ex.Message);
            }
        }
        await hub.PrivateChangedAsync(userId, new { area = "orders", id }, ct);
        await hub.StockChangedAsync(ct);
        return null;
    }

    private static string CleanRequestKey(string? key)
    {
        var k = key?.Trim() ?? string.Empty;
        return k.Length is >= 16 and <= 64 && k.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? k : string.Empty;
    }

    private static Task<Order?> FindAttemptAsync(FruviDbContext db, string userId, string key, CancellationToken ct) =>
        key.Length == 0 || string.IsNullOrEmpty(userId)
            ? Task.FromResult<Order?>(null)
            : db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.UserId == userId && o.RequestKey == key, ct);

    private static object CreatedView(Order order, string? couponMessage = null, bool couponValid = true) => new
    {
        order.Id, order.UserId, order.CustomerName, order.Address, order.DeliveryPlace, order.DeliveryWindow, order.DeliveryDate,
        order.DeliverySlotId, order.AllowEarlyDelivery, order.PaymentMethod, order.PaymentStatus, order.PaymentExpiresAtUtc,
        order.Stage, order.Subtotal, order.Discount, order.CouponDiscount, order.AppliedCouponCode, order.DeliveryFee,
        order.Total, order.Note, order.CreatedAtUtc, order.LineItems, couponMessage, couponValid
    };

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orders").WithTags("Orders");

        // O app pergunta, depois de ficar sem resposta: o meu envio chegou?
        group.MapGet("/attempt/{key}", async (string key, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            await FindAttemptAsync(db, ctx.GetFruviUserId(), CleanRequestKey(key), ct) is { } found
                ? Results.Ok(CreatedView(found))
                : Results.NotFound()).RequireAuthorization("Customer");

        // Admin vê todos; cliente vê só os dele.
        group.MapGet("/", async (bool? archived, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var query = db.Orders.AsNoTracking().Include(o => o.LineItems).Include(o => o.Review).AsQueryable();
            if (!ctx.Can(Permissions.OrdersView))
            {
                var uid = ctx.GetFruviUserId();
                query = query.Where(o => o.UserId == uid);
            }
            else query = archived == true ? query.Where(o => o.ArchivedAtUtc != null) : query.Where(o => o.ArchivedAtUtc == null);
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
            // recusa em vez de trocar o número: o pedido registra exatamente o que a pessoa pediu
            if (items.Any(i => i.Quantity is < 1 or > MaxQtyPerItem)) return Results.BadRequest(new { error = $"Cada item vai de 1 a {MaxQtyPerItem} por pedido.", code = "quantity" });

            var userId = ctx.GetFruviUserId();
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null) return Results.Unauthorized();

            // Resposta perdida no caminho: o mesmo envio devolve o pedido que já existe, sem criar nem cobrar outro.
            var requestKey = CleanRequestKey(req.RequestKey);
            if (requestKey.Length > 0 && await FindAttemptAsync(db, userId, requestKey, ct) is { } already)
                return Results.Ok(CreatedView(already));

            var productIds = items.Select(i => i.ProductId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var cfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();

            // Daqui até gravar é uma transação só: vaga, cupom, estoque, itens e tentativa entram juntos ou não entram.
            Order? created = null;
            CartEvaluationResult? evaluated = null;
            var failure = await OrderTransaction.RunAsync<IResult?>(db, OrderTransaction.Create, async () =>
            {
            if (requestKey.Length > 0 && await FindAttemptAsync(db, userId, requestKey, ct) is { } twin)
                return Results.Ok(CreatedView(twin));
            // preço e disponibilidade são lidos dentro da trava, junto com o resto do pedido
            var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToListAsync(ct);
            var byId = products.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
            var missing = productIds.Where(id => !byId.TryGetValue(id, out var p) || !p.Active || Supply.StateOf(p, DateTime.UtcNow) == Supply.Unavailable).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Alguns itens não estão mais disponíveis. Atualize a sacola.", unavailable = missing });
            // sob consulta: nada é reservado nem cobrado antes de a equipe confirmar com o fornecedor
            var consult = byId.Values.Where(p => Supply.StateOf(p, DateTime.UtcNow) == Supply.Consult).ToList();
            if (consult.Count > 0)
                return Results.BadRequest(new { error = $"{string.Join(", ", consult.Select(p => p.Name))}: fale com a gente antes de comprar, para confirmar se tem.", code = "consult", unavailable = consult.Select(p => p.Id) });
            var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct);

            // Pagamento na entrega: segura a vaga, por isso há um teto de pedidos ainda não aceitos.
            if (!onlinePay && !ctx.IsFruviAdmin() && await db.Orders.CountAsync(o => o.UserId == userId && o.PaymentMethod == "none" && o.Stage == OrderStage.Novo && o.ReleasedAtUtc == null, ct)
                    >= (cfg.MaxOpenCashOrders > 0 ? cfg.MaxOpenCashOrders : config.GetValue("Orders:MaxOpenCashOrders", 3)))
                return Results.UnprocessableEntity(new { error = "Você já tem pedidos para pagar na entrega aguardando confirmação. Espere a equipe confirmar ou pague por Pix.", code = "cash_limit" });

            // Dia/janela: precisa existir, estar aberta e ter vaga.
            var slotCheck = await DeliveryRules.CheckSlotAsync(db, req.DeliverySlot, req.DeliveryDate, ct);
            if (!slotCheck.Ok) return Results.UnprocessableEntity(new { error = slotCheck.Error, code = "delivery_slot" });

            // Endereço salvo que o app escolheu (pela rua); sem isso, o principal.
            var street = (req.Address ?? string.Empty).Trim();
            var defaultAddr = await db.UserAddresses.AsNoTracking()
                .Where(a => a.UserId == userId)
                .OrderByDescending(a => a.Street == street).ThenByDescending(a => a.IsDefault)
                .FirstOrDefaultAsync(ct);

            // Área: cidade atendida, zona ativa OU GPS dentro do raio. Com Delivery:RequireCoverage=true passa a ser obrigatório.
            string zoneId = string.Empty;
            var city = street.Length == 0 || street == defaultAddr?.Street ? DeliveryCities.Of(defaultAddr) : DeliveryCities.In(street);
            if (!string.IsNullOrWhiteSpace(req.ZoneId))
            {
                var zone = await db.DeliveryZones.AsNoTracking().FirstOrDefaultAsync(z => z.Id == req.ZoneId.Trim(), ct);
                if (zone is null || !zone.Active)
                    return Results.UnprocessableEntity(new { error = "Ainda não entregamos nessa região.", code = "delivery_zone" });
                zoneId = zone.Id;
            }
            else if (city.Length > 0) { /* cidade atendida: a distância do aparelho até a base não importa */ }
            else if (req.Lat is double lat && req.Lng is double lng)
            {
                var km = DeliveryRules.DistanceKm(cfg.HubLat, cfg.HubLng, lat, lng);
                if (km > cfg.GeoRadiusKm)
                    return Results.UnprocessableEntity(new { error = $"Seu endereço fica a {km:0.#} km da base; entregamos até {cfg.GeoRadiusKm} km.", code = "delivery_zone" });
            }
            else if (config.GetValue("Delivery:RequireCoverage", false))
            {
                return Results.UnprocessableEntity(new { error = $"Confirme a cidade do endereço. Entregamos em {DeliveryCities.Sentence}.", code = "delivery_city" });
            }
            var coupons = await CouponRewards.AvailableAsync(db, userId, DateTime.UtcNow, ct);
            var priorOrders = await FirstPurchase.PriorAsync(db, userId, ct);
            campaigns = FirstPurchase.For(campaigns, priorOrders);

            await Fruvi.Api.Pricing.ContributionFloors.ApplyAsync(db, byId.Values, ct);
            // Preço oficial por linha (catálogo + campanha + porção), nunca o que o app mandou.
            var priced = items.Select(i =>
            {
                var prod = byId[i.ProductId.Trim()];
                var qty = i.Quantity;
                var line = pricing.ResolveLinePrice(prod, i.Label, campaigns);
                if (!line.LabelRecognized)
                    log.LogWarning("Porção não reconhecida '{Label}' para {ProductId}; cobrado como {Unit}.", i.Label, prod.Id, prod.Unit);
                if (i.UnitPrice is decimal sent && Math.Abs(sent - line.UnitPrice) > 0.05m)
                    log.LogWarning("Preço divergente em {ProductId}: app={Sent} servidor={Server}.", prod.Id, sent, line.UnitPrice);
                return (Prod: prod, Qty: qty, Line: line, Note: Truncate(i.Note, 300));
            }).ToList();

            var cart = priced.Select(p => new CartItemInput(p.Prod.Id, p.Qty, p.Line.UnitPrice, p.Line.Label, p.Line.FloorPrice, p.Prod.Category, p.Line.PromoPct > 0, p.Line.BulkPct > 0)).ToList();
            var rate = DeliveryCities.RateOf(city);
            var eval = pricing.EvaluateCart(new CartEvaluationRequest(
                cart,
                req.CouponCode,
                cfg,
                coupons,
                priorOrders,
                await CouponUsage.BlockAsync(db, coupons, req.CouponCode, userId, DateTime.UtcNow, ct),
                rate.FeeExtra,
                rate.FreeExtra
            ));

            if (eval.Subtotal < cfg.MinOrderValue)
                return Results.UnprocessableEntity(new { error = $"O pedido mínimo é R$ {cfg.MinOrderValue:0.00}. Faltam R$ {cfg.MinOrderValue - eval.Subtotal:0.00}.", code = "min_order", minimum = cfg.MinOrderValue });

            if (req.ExpectedTotal is decimal seen && eval.FinalTotal > seen + 0.01m)
                return Results.Conflict(new
                {
                    error = "O total do pedido mudou. Confira antes de confirmar.",
                    code = "total_changed", total = eval.FinalTotal, expectedTotal = seen,
                    couponMessage = eval.CouponValid ? null : eval.CouponMessage
                });

            var orderId = await NewOrderIdAsync(db, req.Id, ct);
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
                // cupom que não mudou nada no valor não é gasto
                AppliedCouponCode = eval.CouponDiscount > 0 || eval.FreeShipping && !eval.MetaUnlocked ? eval.AppliedCouponCode : null,
                DeliveryFee = eval.DeliveryFee,
                Total = eval.FinalTotal,
                Note = Truncate(req.Note, 500) ?? string.Empty,
                RequestKey = requestKey,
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

            if (await Supply.TakeAsync(db, byId, order.LineItems.ToList(), ct) is { } scarce)
            {
                await StockControl.ReturnAsync(db, order.LineItems.ToList(), ct); // o que já tinha saído da contagem volta
                var message = scarce.AvailableMilli > 0 ? $"Hoje restam só {Supply.Amount(scarce.AvailableMilli, scarce)} de {scarce.Name}. Ajuste a sacola." : $"{scarce.Name} acabou por hoje. Tire da sacola para continuar.";
                return Results.BadRequest(new { error = message, unavailable = new[] { scarce.Id } });
            }

            db.Orders.Add(order);
            // Compra so conta para os algoritmos quando o pedido vale: sem cobranca online agora, com cobranca online ao confirmar o pagamento.
            if (!onlinePay) PaymentService.RecordPurchase(db, order);

            await db.SaveChangesAsync(ct);
            // o custo do dia entra na mesma transação: ou grava o pedido com o retrato, ou não grava nada
            // o cupom entra só na conta dos itens em que ele valeu
            var used = eval.CouponValid ? coupons.FirstOrDefault(c => c.Code.Equals(eval.AppliedCouponCode, StringComparison.OrdinalIgnoreCase)) : null;
            var eligible = used is null ? null : order.LineItems.Where((_, i) => FruviPricingEngine.Eligible(used, cart[i])).ToHashSet();
            await OrderCostRecorder.RecordAsync(db, order, byId, pricing, ct, eligible is null ? null : eligible.Contains);
            await db.SaveChangesAsync(ct);
            await SupplierPortal.AssignAsync(db, order.Id, ct);
            await db.SaveChangesAsync(ct);
            created = order;
            evaluated = eval;
            return null;
            }, ct);
            if (failure is not null) return failure;
            var (order, eval) = (created!, evaluated!);
            await hub.PrivateChangedAsync(order.UserId, new { area = "orders", id = order.Id }, ct);
            await hub.StockChangedAsync(ct);
            return Results.Created($"/api/orders/{order.Id}", CreatedView(order, eval.CouponMessage, eval.CouponValid));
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
            // recusar/cancelar libera vaga e estoque: só pelos caminhos com motivo, e não volta
            if (next == OrderStage.Recusado || ord.ReleasedAtUtc != null)
                return Results.Conflict(new { error = "Para cancelar use a recusa ou o cancelamento com motivo; pedido cancelado não volta.", code = "wrong_stage", stage = (int)ord.Stage });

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
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            await hub.StockChangedAsync(ct);
            return Results.Ok(ord);
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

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
            if (!ctx.Can(Permissions.OrdersOperate) && ord.Stage >= OrderStage.EmRota)
                return Results.Conflict(new { error = "O pedido já saiu para entrega; fale com o suporte para alterar." });

            if (!string.IsNullOrWhiteSpace(req.DeliveryPlace)) ord.DeliveryPlace = Truncate(req.DeliveryPlace, 80)!;
            if (!string.IsNullOrWhiteSpace(req.DeliveryWindow)) ord.DeliveryWindow = Truncate(req.DeliveryWindow, 80)!;
            if (req.TimeConfirmed.HasValue) ord.TimeConfirmed = req.TimeConfirmed.Value;
            await db.SaveChangesAsync(ct);
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, timeConfirmed = ord.TimeConfirmed }, ct);
            return Results.Ok(ord);
        }).RequireAuthorization("Customer");

        // Nada é apagado: "excluir" cancela (se ainda não entregue) e arquiva, com motivo.
        group.MapDelete("/{id}", async (string id, string? reason, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct) =>
            await CloseAsync(id, reason, archive: true, db, hub, gw, lf, ct) is { } problem ? problem : Results.NoContent()).RequirePermission(Permissions.OrdersCancel)
            .RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/cancel", async (string id, RejectRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct) =>
            await CloseAsync(id, req?.Reason, archive: false, db, hub, gw, lf, ct) is { } problem ? problem : Results.Ok(await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstAsync(o => o.Id == id, ct))).RequirePermission(Permissions.OrdersCancel)
            .RequireAuthorization("AdminOnly");

        group.MapGet("/{id}/history", async (string id, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await db.OrderHistories.AsNoTracking().Where(h => h.OrderId == id).OrderBy(h => h.Id).ToListAsync(ct))).RequirePermission(Permissions.OrdersView)
            .RequireAuthorization("AdminOnly");

        // ---- Fluxo do Desk: aceitar -> agendado -> separar -> sair -> entregue ----
        group.MapPost("/{id}/accept", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage != OrderStage.Novo)
                return Results.Conflict(new { error = "Esse pedido já foi tratado.", code = "wrong_stage", stage = (int)ord.Stage });
            if (Undone(ord) is { } undone) return undone;
            if (ord.PaymentStatus == "pending")
                return Results.Conflict(new { error = "Aguardando o pagamento do cliente.", code = "payment_pending" });
            ord.Stage = OrderStage.Agendado;
            ord.AcceptedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/reject", async (string id, RejectRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, IPaymentGateway gw, ILoggerFactory lf, CancellationToken ct) =>
        {
            var reason = Truncate(req?.Reason, 200);
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "Informe o motivo da recusa (o cliente vai ver)." });
            var stage = await db.Orders.AsNoTracking().Where(o => o.Id == id).Select(o => (OrderStage?)o.Stage).FirstOrDefaultAsync(ct);
            if (stage is null) return Results.NotFound();
            if (stage is not (OrderStage.Novo or OrderStage.Agendado))
                return Results.Conflict(new { error = "Só dá para recusar pedido novo ou agendado.", code = "wrong_stage", stage = (int)stage });
            if (await CloseAsync(id, reason, archive: false, db, hub, gw, lf, ct) is { } problem) return problem;
            return Results.Ok(await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstAsync(o => o.Id == id, ct));
        }).RequirePermission(Permissions.OrdersCancel).RequireAuthorization("AdminOnly");

        // Separação em lote: a tela fica local e manda tudo de uma vez. complete=false só salva o progresso.
        group.MapPost("/{id}/separation", async (string id, SeparationRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            // mesma trava da resposta do cliente a uma troca: um dos dois vale inteiro, nunca pela metade
            Order? ord = null;
            var refused = await OrderTransaction.RunAsync<IResult?>(db, OrderTransaction.For(id), async () =>
            {
                ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
                if (ord is null) return Results.NotFound();
                if (ord.Stage == OrderStage.Novo)
                    return Results.Conflict(new { error = "Aceite o pedido antes de separar.", code = "wrong_stage", stage = (int)ord.Stage });
                if (ord.Stage is OrderStage.Recusado or OrderStage.EmRota or OrderStage.Entregue)
                    return Results.Conflict(new { error = "Esse pedido não está mais em separação.", code = "wrong_stage", stage = (int)ord.Stage });
                if (Undone(ord) is { } undone) return undone;

                var picked = (req.PickedItemIds ?? []).ToHashSet();
                var unknown = picked.Where(pid => ord.LineItems.All(i => i.Id != pid)).ToList();
                if (unknown.Count > 0) return Results.BadRequest(new { error = "Itens que não pertencem ao pedido.", unknown });

                foreach (var item in ord.LineItems) item.Picked = picked.Contains(item.Id);
                // item em falta que a Fruvi tirou do pedido não segura a separação
                var removed = await db.SupplierShortages.AsNoTracking().Where(f => f.OrderId == id && f.Status == "removed").Select(f => f.OrderLineItemId).ToListAsync(ct);
                var missing = ord.LineItems.Where(i => !i.Picked && !removed.Contains(i.Id)).Select(i => i.Id).ToList();
                if (req.Complete == true)
                {
                    if (missing.Count > 0) return Results.BadRequest(new { error = "Ainda faltam itens para concluir a separação.", missing });
                    ord.Stage = OrderStage.Conferencia;
                    ord.SeparatedAtUtc = DateTime.UtcNow;
                    // a equipe achou o item: o aviso de falta do fornecedor perde o sentido
                    foreach (var f in await db.SupplierShortages.Where(f => f.OrderId == id && f.Status == "open").ToListAsync(ct))
                        (f.Status, f.DecidedAtUtc, f.DecidedBy) = ("kept", DateTime.UtcNow, db.Actor);
                    await OrderChanges.DropPendingAsync(db, [id], ct);
                }
                else
                {
                    ord.Stage = OrderStage.Separacao;
                    ord.SeparatedAtUtc = null;
                }
                ord.AcceptedAtUtc ??= DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                return null;
            }, ct);
            if (refused is not null || ord is null) return refused ?? Results.NotFound();
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(new { ord.Id, stage = (int)ord.Stage, picked = ord.LineItems.Count(i => i.Picked), total = ord.LineItems.Count, ord.SeparatedAtUtc });
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/dispatch", async (string id, DispatchRequest? req, FruviDbContext db, IHubContext<FruviHub> hub, ILoggerFactory lf, HttpContext ctx, CancellationToken ct) =>
        {
            var ord = await db.Orders.Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null) return Results.NotFound();
            if (ord.Stage != OrderStage.Conferencia)
                return Results.Conflict(new { error = "Conclua a separação antes de sair para entrega.", code = "wrong_stage", stage = (int)ord.Stage });
            if (Undone(ord) is { } undone) return undone;
            var blocked = CheckDispatchAllowed(ord, req?.ConfirmEarly == true);
            if (blocked is not null) return blocked;
            if (req?.ConfirmEarly == true && !ord.AllowEarlyDelivery && IsBeforePromised(ord))
                lf.CreateLogger("Fruvi.Orders").LogWarning("Pedido {OrderId} saiu antes do dia {Date} sem permissão do cliente (por {Admin}).", ord.Id, ord.DeliveryDate, ctx.User.Identity?.Name);
            MarkDispatched(ord);
            await db.SaveChangesAsync(ct);
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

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
            if (string.Equals(req?.ReceivedBy, "vizinho", StringComparison.OrdinalIgnoreCase) && SetNeighbor(ord, req?.Where) is { } refused)
                return refused.Code == "neighbor_where" ? Results.BadRequest(new { error = refused.Error, code = refused.Code }) : Results.Conflict(new { error = refused.Error, code = refused.Code });
            MarkDelivered(ord);
            await db.SaveChangesAsync(ct);
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, stage = (int)ord.Stage }, ct);
            return Results.Ok(ord);
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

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
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, pickedProductId = productId, picked = item.Picked }, ct);
            return Results.Ok(item);
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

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
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, allPicked = true }, ct);
            return Results.Ok(new { id = ord.Id, picked = ord.LineItems.Count });
        }).RequirePermission(Permissions.OrdersOperate).RequireAuthorization("AdminOnly");

        group.MapPost("/{id}/confirm-received", async (
            string id,
            HttpContext ctx,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var ord = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
            if (ord is null || !CanTouch(ctx, ord)) return Results.NotFound();
            if (!ctx.Can(Permissions.OrdersOperate) && ord.Stage < OrderStage.EmRota)
                return Results.Conflict(new { error = "O pedido ainda não saiu para entrega." });

            if (ord.ReleasedAtUtc != null || ord.PaymentStatus == "pending")
                return Results.Conflict(new { error = "Esse pedido não está em entrega." });
            MarkDelivered(ord);
            ord.ConfirmedByClient = true;
            await db.SaveChangesAsync(ct);
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, confirmedByClient = true }, ct);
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
            if (!ctx.Can(Permissions.OrdersOperate) && ord.Stage < OrderStage.Entregue)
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
            await hub.PrivateChangedAsync(ord.UserId, new { area = "orders", id = ord.Id, reviewed = true, stars = review.Stars }, ct);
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

            var isAdmin = ctx.Can(Permissions.ChatReply);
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
            await hub.PrivateChangedAsync(conv.UserId, new { area = "chat", conversationId = conv.Id }, ct);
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
            await hub.PrivateChangedAsync(conv.UserId, new { area = "chat", conversationId = conv.Id, status = conv.Status }, ct);
            return Results.Ok(conv);
        }).RequirePermission(Permissions.ChatReply).WithTags("Conversations").RequireAuthorization("AdminOnly");

        return app;
    }

    public static string OwnConversationId(string userId) => $"chat-{userId}";

    private static bool CanTouch(HttpContext ctx, Order ord)
        => ctx.Can(Permissions.OrdersOperate) || (ord.UserId.Length > 0 && ord.UserId == ctx.GetFruviUserId());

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

    /// <summary>A vaga já foi liberada (dinheiro devolvido ou pedido vencido): ninguém separa nem entrega.</summary>
    private static IResult? Undone(Order o) => o.ReleasedAtUtc is null ? null
        : Results.Conflict(new { error = "Esse pedido foi cancelado e o pagamento devolvido. Não separe nem entregue.", code = "order_undone", stage = (int)o.Stage });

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

    /// <summary>Já é o dia combinado, ou o cliente topa receber antes.</summary>
    internal static bool CanLeaveNow(Order o) => o.AllowEarlyDelivery || !IsBeforePromised(o);

    /// <summary>Anota o vizinho que recebeu. Nulo = deu certo.</summary>
    internal static (string Error, string Code)? SetNeighbor(Order o, string? text)
    {
        if (!o.NeighborOk) return ("O cliente não autorizou deixar com o vizinho.", "neighbor_not_allowed");
        var where = Truncate(text, 80);
        if (string.IsNullOrWhiteSpace(where)) return ("Anote qual casa ou apto do vizinho recebeu.", "neighbor_where");
        o.ReceivedBy = "vizinho";
        o.ReceivedWhere = where;
        return null;
    }

    internal static void MarkDispatched(Order o)
    {
        o.EarlyDispatch = IsBeforePromised(o);
        o.Stage = OrderStage.EmRota;
        o.OutForDeliveryAtUtc ??= DateTime.UtcNow;
    }

    internal static void MarkDelivered(Order o)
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
