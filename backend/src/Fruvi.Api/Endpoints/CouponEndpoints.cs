using Fruvi.Api.Catalog;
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

public static class CouponEndpoints
{
    public sealed record UpsertCouponRequest(
        string? OrigCode,
        string Code,
        string Type,
        decimal Value,
        decimal MinOrder,
        string Description,
        string Conditions,
        string Expires,
        bool Active = true,
        bool? FirstOrderOnly = null,
        string? Reason = null
    );

    public sealed record EvaluateCouponRequest(
        IReadOnlyCollection<CartItemInput> Items,
        string? CouponCode
    );

    public static IEndpointRouteBuilder MapCouponEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/coupons").WithTags("Coupons");
        var admin = app.MapGroup("/api/coupons").WithTags("Coupons").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var list = await CouponRewards.AvailableAsync(db, ctx.GetFruviUserId(), DateTime.UtcNow, ct);
            if (!ctx.IsFruviAdmin()) list = list.Where(c => c.Active).ToList();
            return Results.Ok(list.OrderByDescending(c => c.UpdatedAtUtc).ToList());
        });

        admin.MapPost("/", async (
            UpsertCouponRequest req,
            HttpContext ctx,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var cleanCode = new string((req.Code ?? string.Empty).Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
            if (cleanCode.Length is < 3 or > 24) return Results.BadRequest(new { error = "O código do cupom precisa ter de 3 a 24 letras/números." });

            var type = string.IsNullOrWhiteSpace(req.Type) ? "fixed" : req.Type.Trim().ToLowerInvariant();
            if (type is not ("fixed" or "pct" or "shipping"))
                return Results.BadRequest(new { error = "Tipo inválido. Use fixed, pct ou shipping." });

            // Normalize percentage: accept both 15 and 0.15 cleanly
            var normValue = type == "shipping"
                ? 0m
                : type == "pct"
                    // aceita 15 ou 0.15; teto de 90% para nunca zerar o pedido por engano
                    ? Math.Min(0.9m, req.Value >= 1m ? Math.Round(req.Value / 100m, 4) : Math.Max(0m, req.Value))
                    : Math.Max(0m, req.Value);

            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, req.Reason)) is not { } why)
                return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;

            var label = type == "shipping"
                ? "Frete Grátis"
                : type == "pct"
                    ? $"{Math.Round(normValue * 100m)}% OFF"
                    : $"R$ {Math.Round(normValue)} OFF";

            if (!string.IsNullOrWhiteSpace(req.OrigCode) && !req.OrigCode.Equals(cleanCode, StringComparison.OrdinalIgnoreCase))
            {
                var old = await db.Coupons.FirstOrDefaultAsync(c => c.Code == req.OrigCode.ToUpperInvariant(), ct);
                if (old is not null) db.Coupons.Remove(old);
            }

            var cp = await db.Coupons.FirstOrDefaultAsync(c => c.Code == cleanCode, ct);
            if (cp is null)
            {
                cp = new Coupon { Code = cleanCode, CreatedAtUtc = DateTime.UtcNow };
                db.Coupons.Add(cp);
            }

            cp.Label = label;
            cp.Type = type;
            cp.Value = normValue;
            cp.MinOrder = Math.Max(0m, req.MinOrder);
            cp.Description = string.IsNullOrWhiteSpace(req.Description) ? "Desconto especial Fruvi" : req.Description.Trim();
            cp.Conditions = string.IsNullOrWhiteSpace(req.Conditions)
                ? (cp.MinOrder > 0 ? $"Pedidos acima de R$ {Math.Round(cp.MinOrder)} · Válido em toda a feira" : "Sem valor mínimo · Entrega das 08h às 13h")
                : req.Conditions.Trim();
            cp.Expires = string.IsNullOrWhiteSpace(req.Expires) ? "Tempo limitado" : req.Expires.Trim();
            cp.Active = req.Active;
            if (req.FirstOrderOnly.HasValue) cp.FirstOrderOnly = req.FirstOrderOnly.Value;
            cp.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", code = cp.Code }, ct);
            return Results.Ok(cp);
        }).RequirePermission(Permissions.CouponsEdit);

        admin.MapPatch("/{code}/toggle", async (string code, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var key = code.Trim().ToUpperInvariant();
            var cp = await db.Coupons.FirstOrDefaultAsync(c => c.Code == key, ct);
            if (cp is null) return Results.NotFound();
            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, null)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;
            cp.Active = !cp.Active;
            cp.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", code = cp.Code, active = cp.Active }, ct);
            return Results.Ok(cp);
        }).RequirePermission(Permissions.CouponsEdit);

        admin.MapDelete("/{code}", async (string code, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var key = code.Trim().ToUpperInvariant();
            var cp = await db.Coupons.FirstOrDefaultAsync(c => c.Code == key, ct);
            if (cp is null) return Results.NotFound();
            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, null)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;
            db.Coupons.Remove(cp);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", deleted = key }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.CouponsEdit);

        group.MapPost("/evaluate", async (
            HttpContext ctx,
            EvaluateCouponRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            CancellationToken ct) =>
            Results.Ok(await EvaluateWithServerPricesAsync(ctx, req, db, pricing, ct)));

        return app;
    }

    /// <summary>
    /// Prévia de sacola com preços do BANCO (o preço enviado pelo app é ignorado).
    /// Usado por /api/coupons/evaluate e /api/algorithms/price-cart.
    /// </summary>
    internal static async Task<CartEvaluationResult> EvaluateWithServerPricesAsync(
        HttpContext ctx, EvaluateCouponRequest req, FruviDbContext db, IPricingEngine pricing, CancellationToken ct)
    {
        var items = (req.Items ?? []).Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).Take(80).ToList();
        var ids = items.Select(i => i.ProductId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id) && p.Active).ToListAsync(ct);
        var byId = products.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct);
        var cfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
        var coupons = await CouponRewards.AvailableAsync(db, ctx.GetFruviUserId(), DateTime.UtcNow, ct);

        int? prior = null;
        var uid = ctx.GetFruviUserId();
        if (uid.Length > 0) prior = await FirstPurchase.PriorAsync(db, uid, ct);
        campaigns = FirstPurchase.For(campaigns, prior ?? 0);

        var serverItems = items
            .Where(i => byId.ContainsKey(i.ProductId.Trim()))
            .Select(i =>
            {
                var line = pricing.ResolveLinePrice(byId[i.ProductId.Trim()], i.Variant, campaigns);
                return new CartItemInput(i.ProductId.Trim(), Math.Clamp(i.Quantity, 1, 99), line.UnitPrice, line.Label, line.FloorPrice);
            })
            .ToList();

        return pricing.EvaluateCart(new CartEvaluationRequest(serverItems, req.CouponCode, cfg, coupons, prior));
    }
}
