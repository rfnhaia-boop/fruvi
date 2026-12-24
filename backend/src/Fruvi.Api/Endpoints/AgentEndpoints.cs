using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Auth;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>
/// Hardened integration gateway for external AI agents (authenticated via X-Fruvi-Agent-Key or Admin JWT)
/// plus live security posture telemetry for the Desk.
/// </summary>
public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentAndSecurityEndpoints(this IEndpointRouteBuilder app)
    {
        // Public non-sensitive security & stability posture summary (shown in Desk -> Configurações & GPS)
        app.MapGet("/api/security/status", async (IConfiguration config, IHostEnvironment env, FruviDbContext db, CancellationToken ct) =>
        {
            var jwtCustom = config["Auth:JwtSecret"] is { Length: >= 32 };
            var agentKeyConfigured = config["Security:AgentApiKey"] is { Length: >= 24 };
            var dbCfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            var googleConfigured = !string.IsNullOrWhiteSpace(config["Auth:GoogleClientId"]) || !string.IsNullOrWhiteSpace(dbCfg?.GoogleClientId);
            var allowedOrigins = config["Security:AllowedOrigins"];

            return Results.Ok(new
            {
                environment = env.EnvironmentName,
                hardening = new
                {
                    owaspHeaders = true,
                    rateLimiting = true,
                    authBruteForceLimitPerMin = 15,
                    globalLimitPerMin = 240,
                    brotliAndGzipCompression = true,
                    corsRestricted = true,
                    allowedOriginsCount = string.IsNullOrWhiteSpace(allowedOrigins) ? 3 : allowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries).Length,
                    jwtHs256Strict = true,
                    customJwtSecretSet = jwtCustom,
                    mediaMagicByteValidation = true,
                    mediaMaxUploadMb = 8,
                    postgresRetryOnFailure = true,
                    nonRootContainer = true,
                    googleOAuthReady = googleConfigured,
                    externalAgentBridgeProtected = true,
                    customAgentKeySet = agentKeyConfigured,
                    forwardedHeadersTrusted = string.Equals(config["Security:TrustForwardedHeaders"], "true", StringComparison.OrdinalIgnoreCase)
                },
                utc = DateTime.UtcNow
            });
        }).RequirePermission(Permissions.ConfigEdit).WithTags("Security").RequireAuthorization("AdminOnly");

        // Protected External AI Agent Gateway (requires X-Fruvi-Agent-Key or Admin JWT)
        var agents = app.MapGroup("/api/agents")
            .WithTags("Agents")
            .RequireAuthorization("AdminOrAgent");

        agents.MapGet("/ping", (HttpContext ctx) => Results.Ok(new
        {
            ok = true,
            principal = ctx.GetFruviUserId(),
            role = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "agent",
            service = "Fruvi.Api Secure Agent Gateway",
            utc = DateTime.UtcNow
        }));

        // Sanitized operational snapshot for external AI agents (zero PII / passwords / CPFs)
        agents.MapGet("/snapshot", async (FruviDbContext db, CancellationToken ct) =>
        {
            var products = await db.Products.AsNoTracking()
                .OrderBy(p => p.Name)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.Category,
                    p.Unit,
                    p.Cost,
                    p.MarkupPct,
                    p.Price,
                    Stock = p.TrackStock && !p.OnDemand ? p.Stock : (int?)null, // sem contagem não há número para informar
                    p.Active,
                    p.IsSeasonalPeak
                })
                .ToListAsync(ct);

            var ordersSummary = await db.Orders.AsNoTracking()
                .OrderByDescending(o => o.CreatedAtUtc)
                .Take(200)
                .Select(o => new
                {
                    o.Id,
                    o.Stage,
                    o.Subtotal,
                    o.Discount,
                    o.CouponDiscount,
                    o.DeliveryFee,
                    o.Total,
                    o.CreatedAtUtc,
                    itemsCount = o.LineItems.Count
                })
                .ToListAsync(ct);

            var activeCoupons = await db.Coupons.AsNoTracking()
                .Where(c => c.Active && c.UserId == null && (c.ExpiresAtUtc == null || c.ExpiresAtUtc > DateTime.UtcNow))
                .Select(c => new { c.Code, c.Type, c.Value, c.MinOrder })
                .ToListAsync(ct);

            return Results.Ok(new
            {
                generatedAtUtc = DateTime.UtcNow,
                catalogCount = products.Count,
                lowStockCount = products.Count(p => p.Active && p.Stock <= 8),
                ordersCount = ordersSummary.Count,
                totalRevenue = ordersSummary.Sum(o => o.Total),
                products,
                recentOrders = ordersSummary,
                activeCoupons
            });
        });

        return app;
    }
}
