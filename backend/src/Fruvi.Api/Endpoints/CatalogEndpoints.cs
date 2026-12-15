using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class CatalogEndpoints
{
    public sealed record UpsertProductRequest(
        string? Id,
        string Name,
        string Category,
        string Unit,
        string? SaleMode,
        decimal Cost,
        decimal MarkupPct,
        decimal? Price,
        int Stock,
        string? ImgKey,
        string? CustomImageUrl,
        string? Note,
        string? Badge,
        string? Description,
        bool Active = true,
        bool IsSeasonalPeak = false
    );

    public sealed record ApplyMarkupRequest(decimal GlobalMarkupPct);

    /// <summary>Quantity null = parar de controlar a quantidade deste produto.</summary>
    public sealed record UpdateStockRequest(decimal? Quantity);

    public sealed record UpdatePricingRequest(decimal? Cost, decimal? MarkupPct, decimal? Price, decimal? BoxCost);

    public sealed record UpdateConfigRequest(
        decimal? MinOrderForFreeShipping,
        decimal? StandardDeliveryFee,
        decimal? AutoDiscountPct,
        decimal? GlobalMarkupPct,
        string? Greeting,
        string? ActiveAddress,
        int? GeoRadiusKm,
        double? HubLat = null,
        double? HubLng = null,
        string? EtaRange = null,
        string? CouponBannerText = null,
        string? SectionsJson = null,
        string? QuizJson = null
    );

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/products").WithTags("Catalog");
        var admin = app.MapGroup("/api/products").WithTags("Catalog").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, string? category, string? q, CancellationToken ct) =>
        {
            var isAdmin = Fruvi.Api.Auth.HttpContextAuthExtensions.IsFruviAdmin(ctx);
            var query = db.Products.AsNoTracking().AsQueryable();
            if (!isAdmin) query = query.Where(p => p.Active && (!p.TrackStock || p.StockMilli > 0));
            if (!string.IsNullOrWhiteSpace(category) && !category.Equals("todas", StringComparison.OrdinalIgnoreCase))
                query = query.Where(p => p.Category == category);

            var list = await query.OrderBy(p => p.Name).ToListAsync(ct);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                list = list.Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                                    || p.Description.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (isAdmin) return Results.Ok(list);
            return Results.Ok(list.Select(p => new
            {
                p.Id, p.Category, p.Name, p.ImgKey, p.CustomImageUrl, p.Unit, p.SaleMode, p.Price,
                p.Badge, p.Note, p.Active, p.Stock, p.Description, p.IsSeasonalPeak, p.RefPrice, p.MaxOffPct
            }));
        });

        admin.MapPost("/", async (
            UpsertProductRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 120)
                return Results.BadRequest(new { error = "Nome do produto é obrigatório (até 120 caracteres)." });
            var id = string.IsNullOrWhiteSpace(req.Id)
                ? Slugify(req.Name)
                : Slugify(req.Id);

            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null)
            {
                prod = new Product { Id = id };
                db.Products.Add(prod);
            }

            prod.Name = req.Name.Trim();
            prod.Category = string.IsNullOrWhiteSpace(req.Category) ? "frutas" : req.Category.Trim();
            prod.Unit = string.IsNullOrWhiteSpace(req.Unit) ? "1 kg" : req.Unit.Trim();
            prod.SaleMode = req.SaleMode?.Trim().ToLowerInvariant() is "kg" or "un"
                ? req.SaleMode.Trim().ToLowerInvariant()
                : (prod.Unit.Contains("kg", StringComparison.OrdinalIgnoreCase) ? "kg" : "un");
            prod.Cost = Math.Max(0m, req.Cost);
            prod.MarkupPct = Math.Max(0m, req.MarkupPct);
            prod.Price = req.Price is > 0m ? Math.Round(req.Price.Value, 2) : pricing.CalculateRetailPrice(prod.Cost, prod.MarkupPct);
            // com quantidade controlada, só regrava se alguém mudou o número (senão apagaria as gramas)
            if (prod.TrackStock && Math.Max(0, req.Stock) != prod.Stock) StockControl.Set(prod, req.Stock);
            else if (!prod.TrackStock) prod.Stock = Math.Max(0, req.Stock);
            if (!string.IsNullOrWhiteSpace(req.ImgKey)) prod.ImgKey = req.ImgKey;
            // Só aceita imagem servida pela própria API (evita apontar para site externo / javascript:).
            if (!string.IsNullOrWhiteSpace(req.CustomImageUrl) && req.CustomImageUrl.StartsWith("/api/media/", StringComparison.Ordinal))
                prod.CustomImageUrl = req.CustomImageUrl.Trim();
            prod.Note = req.Note ?? prod.Note;
            prod.Badge = req.Badge ?? prod.Badge;
            prod.Description = req.Description ?? prod.Description;
            prod.Active = req.Active;
            prod.IsSeasonalPeak = req.IsSeasonalPeak;
            prod.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", id = prod.Id }, ct);
            return Results.Ok(prod);
        });

        admin.MapDelete("/{id}", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            db.Products.Remove(prod);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", id }, ct);
            return Results.NoContent();
        });

        admin.MapPatch("/{id}/toggle", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            prod.Active = !prod.Active;
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", id, active = prod.Active }, ct);
            return Results.Ok(prod);
        });

        admin.MapPatch("/{id}/stock", async (string id, UpdateStockRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (req.Quantity is { } quantity) StockControl.Set(prod, quantity);
            else prod.TrackStock = false;
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", id, stock = prod.Stock }, ct);
            return Results.Ok(prod);
        });

        admin.MapPatch("/{id}/pricing", async (
            string id,
            UpdatePricingRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (req.Cost.HasValue) prod.Cost = Math.Max(0m, req.Cost.Value);
            if (req.MarkupPct.HasValue) prod.MarkupPct = Math.Max(0m, req.MarkupPct.Value);
            if (req.BoxCost.HasValue) prod.BoxCost = req.BoxCost.Value > 0m ? req.BoxCost.Value : null;
            prod.Price = req.Price is > 0m ? Math.Round(req.Price.Value, 2) : pricing.CalculateRetailPrice(prod.Cost, prod.MarkupPct);
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", id, price = prod.Price }, ct);
            return Results.Ok(prod);
        });

        admin.MapPost("/apply-markup", async (
            ApplyMarkupRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var pct = Math.Clamp(req.GlobalMarkupPct, 5m, 300m);
            var products = await db.Products.ToListAsync(ct);
            foreach (var p in products)
            {
                p.MarkupPct = pct;
                if (p.Cost > 0) p.Price = pricing.CalculateRetailPrice(p.Cost, pct);
                p.UpdatedAtUtc = DateTime.UtcNow;
            }
            var cfg = await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (cfg is not null) { cfg.GlobalMarkupPct = pct; cfg.UpdatedAtUtc = DateTime.UtcNow; }
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "catalog", markupPct = pct }, ct);
            return Results.Ok(new { updated = products.Count, globalMarkupPct = pct });
        });

        app.MapPut("/api/config", async (
            UpdateConfigRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var cfg = await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (cfg is null) { cfg = new AppConfigSetting { Id = 1 }; db.AppConfigSettings.Add(cfg); }

            if (req.MinOrderForFreeShipping.HasValue) cfg.MinOrderForFreeShipping = Math.Max(10m, req.MinOrderForFreeShipping.Value);
            if (req.StandardDeliveryFee.HasValue) cfg.StandardDeliveryFee = Math.Max(0m, req.StandardDeliveryFee.Value);
            if (req.AutoDiscountPct.HasValue) cfg.AutoDiscountPct = Math.Clamp(req.AutoDiscountPct.Value, 0m, 50m);
            if (req.GlobalMarkupPct.HasValue) cfg.GlobalMarkupPct = Math.Clamp(req.GlobalMarkupPct.Value, 5m, 300m);
            if (!string.IsNullOrWhiteSpace(req.Greeting)) cfg.Greeting = req.Greeting.Trim();
            if (!string.IsNullOrWhiteSpace(req.ActiveAddress)) cfg.ActiveAddress = req.ActiveAddress.Trim();
            if (req.GeoRadiusKm.HasValue) cfg.GeoRadiusKm = Math.Clamp(req.GeoRadiusKm.Value, 1, 50);
            if (req.HubLat is >= -90 and <= 90) cfg.HubLat = req.HubLat.Value;
            if (req.HubLng is >= -180 and <= 180) cfg.HubLng = req.HubLng.Value;
            if (!string.IsNullOrWhiteSpace(req.EtaRange)) cfg.EtaRange = OrderEndpoints.Truncate(req.EtaRange, 40)!;
            if (req.CouponBannerText is not null) cfg.CouponBannerText = OrderEndpoints.Truncate(req.CouponBannerText, 160) ?? string.Empty;
            if (req.SectionsJson is not null)
            {
                if (!IsJsonUpTo(req.SectionsJson, 4_000)) return Results.BadRequest(new { error = "sectionsJson inválido." });
                cfg.SectionsJson = req.SectionsJson;
            }
            if (req.QuizJson is not null)
            {
                if (!IsJsonUpTo(req.QuizJson, 30_000)) return Results.BadRequest(new { error = "quizJson inválido ou grande demais." });
                cfg.QuizJson = req.QuizJson;
            }
            cfg.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await hub.Clients.All.SendAsync("StateChanged", new { area = "config" }, ct);
            return Results.Ok(cfg);
        }).WithTags("Config").RequireAuthorization("AdminOnly");

        return app;
    }

    // Aceita vazio (limpa) ou JSON bem formado dentro do limite de tamanho.
    private static bool IsJsonUpTo(string text, int max)
    {
        if (text.Length == 0) return true;
        if (text.Length > max) return false;
        try { System.Text.Json.JsonDocument.Parse(text).Dispose(); return true; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static string Slugify(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        var slug = new string(chars);
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        return slug.Trim('-') is { Length: > 0 } s ? s : $"prod-{Guid.NewGuid():N}"[..12];
    }
}
