using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Auth;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public sealed record ShopEventIn(
    string? Type, string? ProductId, string? SourceProductId, string? Surface, int? Position,
    string? AlgorithmId, string? AlgorithmVersion, string? Variant, string? Query, int? ResultCount,
    decimal? Value, int? Quantity, long? At);

public sealed record ShopEventBatch(string? SessionId, bool Consent, List<ShopEventIn>? Events);

/// <summary>M2 — coleta de dados para aprendizado (com consentimento) e resumo para o Desk.</summary>
public static class EventEndpoints
{
    public const int MaxBatch = 50;

    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/events");

        // Coleta em lote. Sem consentimento nada é gravado. Compra nunca vem do app.
        group.MapPost("/", async (HttpContext ctx, ShopEventBatch batch, FruviDbContext db, CancellationToken ct) =>
        {
            if (!batch.Consent || batch.Events is null || batch.Events.Count == 0)
                return Results.Accepted(value: new { accepted = 0, dropped = batch.Events?.Count ?? 0, reason = batch.Consent ? "empty" : "no_consent" });
            var session = Clean(batch.SessionId, 64);
            if (session is null || session.Length < 8) return Results.BadRequest(new { error = "session_invalid" });

            var userId = ctx.GetFruviUserId();
            var now = DateTime.UtcNow;
            var rows = new List<ShopEvent>();
            var dropped = 0;
            foreach (var e in batch.Events.Take(MaxBatch))
            {
                var type = e.Type?.Trim() ?? "";
                if (!ShopEventRules.ClientTypes.Contains(type)) { dropped++; continue; }
                var surface = e.Surface is { Length: > 0 } && ShopEventRules.Surfaces.Contains(e.Surface) ? e.Surface : null;
                if (type is "impression" or "click" && surface is null) { dropped++; continue; }
                var variant = e.Variant is { Length: > 0 } && ShopEventRules.Variants.Contains(e.Variant) ? e.Variant : null;
                var at = e.At is long ms && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(ms, 0, now.AddMinutes(5).Ticks / 10_000 - 62_135_596_800_000L)).UtcDateTime : now;
                if (at > now) at = now;
                if (at < now.AddHours(-24)) at = now; // lote velho demais não vira histórico falso
                rows.Add(new ShopEvent
                {
                    SessionId = session,
                    UserId = userId,
                    EventType = type,
                    ProductId = Clean(e.ProductId, 64),
                    SourceProductId = Clean(e.SourceProductId, 64),
                    Surface = surface,
                    Position = e.Position is int p ? Math.Clamp(p, 0, 100) : null,
                    AlgorithmId = Clean(e.AlgorithmId, 40),
                    AlgorithmVersion = Clean(e.AlgorithmVersion, 20),
                    Variant = variant,
                    Query = type is "search" or "search_no_result" ? Fruvi.Api.Catalog.CatalogService.SafeQuery(Clean(e.Query, 80))?.ToLowerInvariant() : null,
                    ResultCount = e.ResultCount is int rc ? Math.Clamp(rc, 0, 10_000) : null,
                    Value = e.Value is decimal v ? Math.Clamp(v, 0m, 100_000m) : null,
                    Quantity = e.Quantity is int q ? Math.Clamp(q, 0, 1_000) : null,
                    OccurredAtUtc = at,
                    ReceivedAtUtc = now
                });
            }
            if (rows.Count > 0) { db.ShopEvents.AddRange(rows); await db.SaveChangesAsync(ct); }
            return Results.Accepted(value: new { accepted = rows.Count, dropped });
        }).RequireRateLimiting("events");

        // Resumo real do que foi coletado (Desk › Agentes › Aprendizado › Dados coletados).
        group.MapGet("/summary", async (FruviDbContext db, int? days, CancellationToken ct) =>
        {
            var d = Math.Clamp(days ?? 7, 1, 90);
            var since = DateTime.UtcNow.AddDays(-d);
            var q = db.ShopEvents.AsNoTracking().Where(x => x.OccurredAtUtc >= since);

            var byType = await q.GroupBy(x => x.EventType).Select(g => new { type = g.Key, count = g.Count() }).ToListAsync(ct);
            var sessions = await q.Select(x => x.SessionId).Distinct().CountAsync(ct);
            var surfaces = await q.Where(x => x.Surface != null && (x.EventType == "impression" || x.EventType == "click" || x.EventType == "add_to_cart"))
                .GroupBy(x => new { x.Surface, x.EventType }).Select(g => new { surface = g.Key.Surface!, type = g.Key.EventType, count = g.Count() }).ToListAsync(ct);
            var algos = await q.Where(x => x.AlgorithmId != null && (x.EventType == "impression" || x.EventType == "click" || x.EventType == "add_to_cart"))
                .GroupBy(x => new { x.AlgorithmId, x.AlgorithmVersion, x.Variant, x.EventType })
                .Select(g => new { algorithm = g.Key.AlgorithmId!, version = g.Key.AlgorithmVersion, variant = g.Key.Variant, type = g.Key.EventType, count = g.Count() }).ToListAsync(ct);
            var noResult = await q.Where(x => x.EventType == "search_no_result" && x.Query != null)
                .GroupBy(x => x.Query!).Select(g => new { query = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(8).ToListAsync(ct);
            var stockouts = await q.Where(x => x.EventType == "stockout_seen" && x.ProductId != null)
                .GroupBy(x => x.ProductId!).Select(g => new { productId = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(8).ToListAsync(ct);
            var orders = await db.Orders.AsNoTracking().CountAsync(o => o.CreatedAtUtc >= since && o.Stage > Fruvi.Domain.Enums.OrderStage.Recusado, ct);
            var purchasesTracked = byType.FirstOrDefault(x => x.type == "purchase")?.count ?? 0;
            var total = byType.Sum(x => x.count);
            var first = total > 0 ? await q.MinAsync(x => (DateTime?)x.OccurredAtUtc, ct) : null;

            return Results.Ok(new
            {
                days = d,
                total,
                sessions,
                firstEventUtc = first,
                byType = byType.OrderByDescending(x => x.count),
                surfaces,
                algorithms = algos,
                searchesWithoutResult = noResult,
                stockoutsSeen = stockouts,
                orders,
                purchasesTracked,
                // Pontos de partida do M5: quanto falta para o algoritmo sair do modo Sombra.
                readiness = new { minOrders = 200, ordersNow = orders, minPairs = 20, note = "Pares e pedidos mínimos medidos no M5; aqui só o contador de pedidos." }
            });
        }).RequirePermission(Permissions.ConfigEdit).RequireAuthorization("AdminOnly");

        return app;
    }

    private static string? Clean(string? v, int max)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var t = new string(v.Trim().Where(c => !char.IsControl(c)).ToArray());
        return t.Length == 0 ? null : t.Length > max ? t[..max] : t;
    }
}
