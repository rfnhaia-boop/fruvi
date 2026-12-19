using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Payments;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class BootstrapEndpoints
{
    public static IEndpointRouteBuilder MapBootstrapEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", async (FruviDbContext db, CancellationToken ct) =>
        {
            var canConnect = await db.Database.CanConnectAsync(ct);
            var productCount = canConnect ? await db.Products.CountAsync(ct) : 0;
            var body = new
            {
                status = canConnect ? "healthy" : "degraded",
                service = "Fruvi.Api (.NET 8)",
                database = db.Database.ProviderName,
                products = productCount,
                utc = DateTime.UtcNow
            };
            return canConnect ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
        }).WithTags("Health").DisableRateLimiting();

        // Estado inicial do app/Desk. O que cada um recebe depende de quem está logado:
        // visitante = só vitrine (catálogo, cupons ativos, campanhas, regras de frete);
        // cliente = vitrine + os próprios dados; admin = tudo (Desk).
        app.MapGet("/api/state/bootstrap", async (
            HttpContext ctx,
            FruviDbContext db,
            IRecommendationEngine recEngine,
            CancellationToken ct) =>
        {
            var isAdmin = ctx.IsFruviAdmin();
            var seesOrders = ctx.Can(Permissions.OrdersView);
            var userId = ctx.IsFruviCustomerOrAdmin() ? ctx.GetFruviUserId() : string.Empty;

            var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            await CouponRewards.GrantAsync(db, userId, DateTime.UtcNow, ct);
            var coupons = (await CouponRewards.AvailableAsync(db, userId, DateTime.UtcNow, ct))
                .Where(c => isAdmin || c.Active).OrderByDescending(c => c.UpdatedAtUtc).ToList();
            var campaigns = await db.Campaigns.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync(ct);
            var config = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
            var zonesQuery = db.DeliveryZones.AsNoTracking().AsQueryable();
            var slotsQuery = db.DeliverySlots.AsNoTracking().AsQueryable();
            if (!isAdmin) { zonesQuery = zonesQuery.Where(z => z.Active); slotsQuery = slotsQuery.Where(s => s.Active); }
            var zones = await zonesQuery.OrderBy(z => z.SortOrder).ThenBy(z => z.Name).ToListAsync(ct);
            var slots = await slotsQuery.OrderBy(s => s.SortOrder).ThenBy(s => s.StartHour).ToListAsync(ct);
            var weights = await db.AlgorithmWeights.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AlgorithmWeightConfig();

            UserProfile? profile = null;
            List<UserAddress> addresses = [];
            List<UserPaymentMethod> payments = [];
            List<string> favorites = [];
            List<UserInteractionEvent> recentEvents = [];
            List<Order> orders = [];
            List<Order> myOrders = [];
            List<object> conversations = [];

            if (userId.Length > 0)
            {
                profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
                addresses = await db.UserAddresses.AsNoTracking().Where(a => a.UserId == userId).ToListAsync(ct);
                payments = await db.UserPaymentMethods.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
                favorites = await db.UserFavorites.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.ProductId).ToListAsync(ct);
                recentEvents = await db.InteractionEvents.AsNoTracking()
                    .Where(e => e.UserId == userId)
                    .OrderByDescending(e => e.OccurredAtUtc)
                    .Take(100)
                    .ToListAsync(ct);

                var ordersQuery = db.Orders.AsNoTracking().Include(o => o.LineItems).Include(o => o.Review).AsQueryable();
                if (seesOrders) ordersQuery = ordersQuery.Where(o => o.ArchivedAtUtc == null);
                if (!seesOrders) ordersQuery = ordersQuery.Where(o => o.UserId == userId);
                orders = await ordersQuery.OrderByDescending(o => o.CreatedAtUtc).Take(seesOrders ? 300 : 50).ToListAsync(ct);
                myOrders = orders.Where(o => o.UserId == userId).ToList();
                // quem ja comprou nao ve (nem paga) o preco de primeira compra; a equipe ve tudo
                if (!isAdmin) campaigns = FirstPurchase.For(campaigns, await FirstPurchase.PriorAsync(db, userId, ct));

                if (ctx.Can(Permissions.ChatReply))
                {
                    var all = await db.Conversations.AsNoTracking().Include(c => c.Messages).ToListAsync(ct);
                    conversations = all.Select(c => (object)ToConversationDto(c, c.Id)).ToList();
                }
                else
                {
                    var ownId = OrderEndpoints.OwnConversationId(userId);
                    var own = await db.Conversations.AsNoTracking().Include(c => c.Messages).FirstOrDefaultAsync(c => c.Id == ownId, ct);
                    // O app do cliente procura a conversa "conv-1": devolvemos a dele com esse apelido.
                    if (own is not null) conversations.Add(ToConversationDto(own, "conv-1"));
                }
            }

            var recommendations = recEngine.RankProducts(new RecommendationContext(
                profile ?? new UserProfile(),
                products,
                new HashSet<string>(favorites, StringComparer.OrdinalIgnoreCase),
                myOrders,
                recentEvents,
                [],
                weights,
                Limit: 12
            ));

            return Results.Ok(new
            {
                engine = "Fruvi .NET 8 · Operação Real",
                viewer = userId.Length == 0 ? "anonymous" : (isAdmin ? "admin" : "customer"),
                // Custo e margem só para o admin; o cliente vê preço de venda.
                products = !isAdmin ? products.Select(ToPublicProduct).ToList() : (object)(ctx.Can(Permissions.CostsView) ? products : PublicViews.HideCosts(products)),
                coupons,
                campaigns,
                orders,
                profile,
                addresses,
                payments,
                favorites,
                config = isAdmin ? (object)config : new
                {
                    config.MinOrderForFreeShipping,
                    config.StandardDeliveryFee,
                    config.AutoDiscountPct,
                    config.GeoHubName,
                    config.GeoRadiusKm,
                    config.EtaRange,
                    config.CouponBannerText,
                    config.SectionsJson,
                    config.QuizJson
                },
                deliveryZones = zones,
                deliverySlots = slots,
                conversations,
                algorithmWeights = ctx.Can(Permissions.ConfigEdit) ? weights : null,
                recommendations = PublicViews.Recommendations(recommendations, ctx.Can(Permissions.CostsView))
            });
        }).WithTags("Bootstrap");

        // Zera dados operacionais (pedidos, avaliações, chat, telemetria) preservando catálogo e cupons.
        // Só admin, e exige confirmação explícita no corpo para evitar clique acidental/CSRF.
        app.MapPost("/api/admin/reset-operations", async (
            ResetRequest? req,
            HttpContext ctx,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            ILoggerFactory loggerFactory,
            IHostEnvironment env,
            CancellationToken ct) =>
        {
            if (!env.IsDevelopment())
                return Results.Json(new { error = "Zerar a operação é bloqueado em produção. Cancele ou arquive os pedidos.", code = "reset_blocked" }, statusCode: 403);
            if (!string.Equals(req?.Confirm, "ZERAR", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "Envie { \"confirm\": \"ZERAR\" } para confirmar." });

            loggerFactory.CreateLogger("Fruvi.Admin").LogWarning("reset-operations executado por {Admin}.", ctx.User.Identity?.Name);
            db.AllowOrderDeletion = true;
            db.OrderReviews.RemoveRange(db.OrderReviews);
            db.OrderLineItems.RemoveRange(db.OrderLineItems);
            db.Orders.RemoveRange(db.Orders);
            db.ChatMessages.RemoveRange(db.ChatMessages);
            db.Conversations.RemoveRange(db.Conversations);
            db.InteractionEvents.RemoveRange(db.InteractionEvents);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "reset" }, ct);
            return Results.Ok(new { reset = true, orders = 0, revenue = 0m, message = "Operação zerada para teste real." });
        }).RequirePermission(Permissions.ConfigEdit).WithTags("Admin").RequireAuthorization("AdminOnly");

        return app;
    }

    public sealed record ResetRequest(string? Confirm);

    private static object ToPublicProduct(Product p) => new
    {
        p.Id,
        p.Category,
        p.Name,
        p.ImgKey,
        p.CustomImageUrl,
        p.Unit,
        p.SaleMode,
        p.Price,
        p.Badge,
        p.Note,
        Active = p.Active && !Fruvi.Api.Catalog.StockControl.SoldOut(p), // acabou: some da loja
        p.Stock,
        p.Description,
        p.IsSeasonalPeak,
        p.RefPrice,
        p.MaxOffPct,
        p.UpdatedAtUtc
    };

    private static object ToConversationDto(Conversation c, string exposedId) => new
    {
        id = exposedId,
        c.CustomerName,
        c.Address,
        c.OrderId,
        c.IssueTag,
        c.Status,
        c.Unread,
        messages = c.Messages.OrderBy(m => m.CreatedAtUtc).Select(m => new { m.From, m.Text, m.TimeLabel, m.CreatedAtUtc })
    };
}
