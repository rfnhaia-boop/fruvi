using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class AlgorithmEndpoints
{
    public sealed record RecommendRequest(
        string? UserId = null, // ignorado: vale o usuário do token
        IReadOnlyCollection<string>? CartProductIds = null,
        string? CategoryFilter = null,
        int Limit = 12
    );

    public sealed record ReplenishmentRequest(
        string? UserId = null, // ignorado: vale o usuário do token
        IReadOnlyCollection<string>? CartProductIds = null,
        decimal MissingForFreeShipping = 0m,
        int Limit = 6
    );

    public sealed record TrackEventRequest(
        string? UserId,
        string? ProductId,
        string EventType,
        string? QueryOrContext = null,
        decimal? NumericWeight = null
    );

    public static IEndpointRouteBuilder MapAlgorithmEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/algorithms").WithTags("Algorithms");

        group.MapPost("/recommend", async (
            HttpContext ctx,
            RecommendRequest req,
            FruviDbContext db,
            IRecommendationEngine recEngine,
            CancellationToken ct) =>
        {
            // userId do corpo é ignorado: só o usuário do token (visitante = recomendação genérica).
            var userId = ctx.GetFruviUserId();
            var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct) ?? new UserProfile();
            var catalog = await db.Products.AsNoTracking().ToListAsync(ct);
            var favs = await db.UserFavorites.AsNoTracking()
                .Where(f => f.UserId == userId)
                .Select(f => f.ProductId)
                .ToListAsync(ct);
            var pastOrders = await db.Orders.AsNoTracking()
                .Include(o => o.LineItems)
                .Where(o => o.UserId == userId)
                .ToListAsync(ct);
            var events = await db.InteractionEvents.AsNoTracking()
                .Where(e => e.UserId == userId)
                .OrderByDescending(e => e.OccurredAtUtc)
                .Take(150)
                .ToListAsync(ct);
            var weights = await db.AlgorithmWeights.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AlgorithmWeightConfig();

            var ranked = recEngine.RankProducts(new RecommendationContext(
                profile,
                catalog,
                new HashSet<string>(favs, StringComparer.OrdinalIgnoreCase),
                pastOrders,
                events,
                req.CartProductIds ?? [],
                weights,
                Math.Clamp(req.Limit, 1, 50),
                req.CategoryFilter
            ));

            return Results.Ok(new
            {
                engine = "FruviRecommendationEngine v1",
                signalsUsed = new
                {
                    favoritesCount = favs.Count,
                    ordersAnalyzed = pastOrders.Count,
                    telemetryEvents = events.Count,
                    quizProfile = $"{profile.QuizEstilo}/{profile.QuizPonto}/{profile.QuizMomento}"
                },
                weights = ctx.Can(Permissions.ConfigEdit) ? weights : null,
                recommendations = PublicViews.Recommendations(ranked, ctx.Can(Permissions.CostsView))
            });
        });

        group.MapGet("/bulk-tier", (int kg, decimal basePrice, IPricingEngine pricing) =>
            Results.Ok(pricing.EvaluateBulkKgTier(Math.Clamp(kg, 1, 500), basePrice)));

        group.MapPost("/price-cart", async (
            HttpContext ctx,
            CouponEndpoints.EvaluateCouponRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            CancellationToken ct) =>
            Results.Ok(await CouponEndpoints.EvaluateWithServerPricesAsync(ctx, req, db, pricing, ct)));

        group.MapPost("/replenishment", async (
            HttpContext ctx,
            ReplenishmentRequest req,
            FruviDbContext db,
            IReplenishmentEngine replenishment,
            CancellationToken ct) =>
        {
            var userId = ctx.GetFruviUserId();
            var catalog = await db.Products.AsNoTracking().ToListAsync(ct);
            var favs = await db.UserFavorites.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.ProductId).ToListAsync(ct);
            var orders = await db.Orders.AsNoTracking().Include(o => o.LineItems).Where(o => o.UserId == userId).ToListAsync(ct);

            var suggestions = replenishment.SuggestForCartAndHistory(
                catalog,
                req.CartProductIds ?? [],
                new HashSet<string>(favs, StringComparer.OrdinalIgnoreCase),
                orders,
                Math.Clamp(req.MissingForFreeShipping, 0m, 10_000m),
                Math.Clamp(req.Limit, 1, 30)
            );

            return Results.Ok(new { engine = "FruviReplenishmentEngine v1", suggestions });
        });

        group.MapPost("/events", async (HttpContext ctx, TrackEventRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (!Enum.TryParse<InteractionEventType>(req.EventType, true, out var evType) || !Enum.IsDefined(evType))
                evType = InteractionEventType.ViewProduct;
            // Compra só é registrada pelo próprio pedido (não dá para "forjar" histórico de compra).
            if (evType == InteractionEventType.Purchase) return Results.BadRequest(new { error = "Evento reservado." });

            // Visitante não grava telemetria (evita encher o banco com eventos anônimos).
            var userId = ctx.GetFruviUserId();
            if (userId.Length == 0) return Results.Accepted();

            var ev = new UserInteractionEvent
            {
                UserId = userId,
                ProductId = OrderEndpoints.Truncate(req.ProductId, 64),
                EventType = evType,
                QueryOrContext = OrderEndpoints.Truncate(req.QueryOrContext, 200),
                NumericWeight = req.NumericWeight is decimal w ? Math.Clamp(w, -1000m, 1000m) : null,
                OccurredAtUtc = DateTime.UtcNow
            };
            db.InteractionEvents.Add(ev);
            await db.SaveChangesAsync(ct);
            return Results.Accepted($"/api/algorithms/events/{ev.Id}", new { ev.Id, ev.EventType, ev.ProductId });
        });

        group.MapGet("/weights", async (FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await db.AlgorithmWeights.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AlgorithmWeightConfig())).RequirePermission(Permissions.ConfigEdit)
            .RequireAuthorization("AdminOnly");

        group.MapPut("/weights", async (AlgorithmWeightConfig input, FruviDbContext db, CancellationToken ct) =>
        {
            var cfg = await db.AlgorithmWeights.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (cfg is null) { cfg = new AlgorithmWeightConfig { Id = 1 }; db.AlgorithmWeights.Add(cfg); }

            cfg.QuizAffinityWeight = Math.Clamp(input.QuizAffinityWeight, 0, 100);
            cfg.FavoriteBoostWeight = Math.Clamp(input.FavoriteBoostWeight, 0, 100);
            cfg.CategoryAffinityWeight = Math.Clamp(input.CategoryAffinityWeight, 0, 100);
            cfg.PurchaseRecencyWeight = Math.Clamp(input.PurchaseRecencyWeight, 0, 100);
            cfg.TelemetryEngagementWeight = Math.Clamp(input.TelemetryEngagementWeight, 0, 100);
            cfg.MarginAndFreshnessWeight = Math.Clamp(input.MarginAndFreshnessWeight, 0, 100);
            cfg.RecencyHalfLifeDays = Math.Clamp(input.RecencyHalfLifeDays, 1, 90);
            cfg.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(cfg);
        }).RequirePermission(Permissions.ConfigEdit).RequireAuthorization("AdminOnly");

        return app;
    }
}
