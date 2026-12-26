using Fruvi.Api.Auth;
using Fruvi.Api.Payments;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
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
        bool IsSeasonalPeak = false,
        // quantidade contada (pede stock.edit); entra na mesma gravação do produto
        decimal? Quantity = null,
        string? Reason = null,
        // menor porção em gramas; sem o campo, fica como está
        int? MinPortionG = null
    );

    private static IResult Forbidden(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status403Forbidden);

    public sealed record ApplyMarkupRequest(decimal GlobalMarkupPct, string? Reason = null);

    /// <summary>Quantity null = parar de controlar a quantidade deste produto.</summary>
    public sealed record UpdateStockRequest(decimal? Quantity);

    public sealed record UpdatePricingRequest(decimal? Cost, decimal? MarkupPct, decimal? Price, decimal? BoxCost, string? Reason = null);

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
        string? QuizJson = null,
        int? MaxOpenCashOrders = null,
        int? CashAcceptHours = null,
        decimal? MinOrderValue = null
    );

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/products").WithTags("Catalog");
        var admin = app.MapGroup("/api/products").WithTags("Catalog").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, string? category, string? q, CancellationToken ct) =>
        {
            var isAdmin = Fruvi.Api.Auth.HttpContextAuthExtensions.IsFruviAdmin(ctx);
            var query = db.Products.AsNoTracking().AsQueryable();
            if (!isAdmin) query = query.Where(p => p.Active);
            if (!string.IsNullOrWhiteSpace(category) && !category.Equals("todas", StringComparison.OrdinalIgnoreCase))
                query = query.Where(p => p.Category == category);

            var list = await query.OrderBy(p => p.Name).ToListAsync(ct);
            if (!isAdmin) list = list.Where(p => !Supply.Out(p, DateTime.UtcNow)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                var aliases = await db.ProductProfiles.AsNoTracking().ToDictionaryAsync(p => p.ProductId, p => p.Aliases, ct);
                list = list.Where(p => Fruvi.Algorithms.Catalog.CatalogText.Score(term, p.Name, aliases.GetValueOrDefault(p.Id, "").Split(';'), [p.Category]) > 0
                                    || p.Description.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (isAdmin) return Results.Ok(ctx.Can(Permissions.CostsView) ? list : PublicViews.HideCosts(list));
            await Fruvi.Api.Pricing.ContributionFloors.ApplyAsync(db, list, ct);
            var now = DateTime.UtcNow;
            var cap = Fruvi.Api.Catalog.PublicProduct.DiscountCaps(await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct),
                await CouponRewards.AvailableAsync(db, ctx.IsFruviCustomerOrAdmin() ? ctx.GetFruviUserId() : string.Empty, now, ct, false),
                await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).Select(x => x.AutoDiscountPct).FirstOrDefaultAsync(ct));
            return Results.Ok(list.Select(p => Fruvi.Api.Catalog.PublicProduct.View(p, Fruvi.Api.Catalog.PublicProduct.For(cap, p))));
        });

        admin.MapPost("/", async (
            HttpContext ctx,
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

            var isNew = db.Entry(prod).State == EntityState.Added;
            var before = (prod.Price, prod.Cost, prod.MarkupPct);
            var stockBefore = (prod.TrackStock, prod.StockMilli, prod.Stock, prod.Active);
            prod.Name = req.Name.Trim();
            prod.Category = string.IsNullOrWhiteSpace(req.Category) ? "frutas" : req.Category.Trim();
            prod.Unit = string.IsNullOrWhiteSpace(req.Unit) ? "1 kg" : req.Unit.Trim();
            prod.SaleMode = req.SaleMode?.Trim().ToLowerInvariant() is "kg" or "un"
                ? req.SaleMode.Trim().ToLowerInvariant()
                : (prod.Unit.Contains("kg", StringComparison.OrdinalIgnoreCase) ? "kg" : "un");
            if (req.MinPortionG is { } least) prod.MinPortionG = least < 500 && Product.SmallPortions.Contains(least) ? least : 0;
            prod.Cost = Math.Max(0m, req.Cost);
            prod.MarkupPct = Math.Max(0m, req.MarkupPct);
            prod.Price = req.Price is > 0m ? Math.Round(req.Price.Value, 2, MidpointRounding.AwayFromZero) : pricing.CalculateRetailPrice(prod.Cost, prod.MarkupPct);
            prod.MarkupPct = Fruvi.Algorithms.Pricing.PricingGuard.StoredMarkup(prod.Price, prod.Cost, prod.MarkupPct);
            // com quantidade controlada, só regrava se alguém mudou o número (senão apagaria as gramas)
            if (prod.TrackStock && Math.Max(0, req.Stock) != prod.Stock) StockControl.Set(prod, req.Stock);
            else if (!prod.TrackStock) prod.Stock = Math.Max(0, req.Stock);
            var (oldKey, oldUrl, shownBefore) = (prod.ImgKey, prod.CustomImageUrl ?? "", ImageLibrary.KeyOf(prod));
            // Só aceita imagem servida pela própria API (evita apontar para site externo / javascript:).
            var custom = req.CustomImageUrl?.StartsWith(ImageLibrary.UrlPrefix, StringComparison.Ordinal) == true ? req.CustomImageUrl.Split('?')[0].Trim() : null;
            if (!string.IsNullOrWhiteSpace(req.ImgKey))
            {
                // escolheu uma foto do app: a enviada antes deixa de valer
                if (custom is null && req.ImgKey != prod.ImgKey) prod.CustomImageUrl = null;
                prod.ImgKey = req.ImgKey;
            }
            if (custom is not null) prod.CustomImageUrl = custom;
            if (!isNew && ImageLibrary.KeyOf(prod) != shownBefore)
                db.ProductImageChanges.Add(new ProductImageChange
                {
                    ProductId = prod.Id, OldKey = oldKey, OldUrl = oldUrl, NewKey = prod.ImgKey, NewUrl = prod.CustomImageUrl ?? "",
                    Note = "troca pela edição do produto", By = db.Actor
                });
            prod.Note = req.Note ?? prod.Note;
            prod.Badge = req.Badge ?? prod.Badge;
            prod.Description = req.Description ?? prod.Description;
            // rascunho só entra na loja por quem pode publicar; arquivado, só pela ficha
            if (!isNew && await CatalogService.GuardActivationAsync(db, new Product { Id = id, Active = stockBefore.Active }, req.Active, ctx.Can(Permissions.CatalogPublish), ct) is { } blocked)
                return Results.Json(new { error = blocked.Error }, statusCode: blocked.Status);
            prod.Active = req.Active;
            if (!isNew && req.Active) await CatalogService.ClearStateAsync(db, id, ct);
            prod.IsSeasonalPeak = req.IsSeasonalPeak;
            prod.UpdatedAtUtc = DateTime.UtcNow;
            // tudo conferido antes de gravar: ou a edição inteira vale, ou nada muda
            if (req.Quantity is { } counted)
            {
                if (!ctx.Can(Permissions.StockEdit)) return Forbidden("Você não tem permissão para mudar o estoque.");
                StockControl.Set(prod, counted);
            }
            var priceChanged = before != (prod.Price, prod.Cost, prod.MarkupPct);
            if (priceChanged && !ctx.Can(Permissions.PricesEdit)) return Forbidden("Você não tem permissão para mudar preço ou custo.");
            if (!isNew && stockBefore != (prod.TrackStock, prod.StockMilli, prod.Stock, prod.Active) && !ctx.Can(Permissions.StockEdit))
                return Forbidden("Você não tem permissão para mudar estoque ou disponibilidade.");
            if (!isNew && priceChanged)
            {
                if (ChangeReasons.Find(ChangeReasons.Price, ChangeReasons.Given(ctx, req.Reason)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Price);
                db.ChangeReason = why;
            }

            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "catalog", id = prod.Id }, ct);
            return Results.Ok(prod);
        }).RequirePermission(Permissions.ProductsEdit);

        // com venda, custo ou vínculo registrado o produto é arquivado, nunca apagado
        admin.MapDelete("/{id}", async (string id, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (await CatalogService.HasHistoryAsync(db, id, ct))
            {
                if (!ctx.Can(Permissions.ProductsArchive)) return Forbidden("Esse produto tem histórico: só pode ser arquivado, e você não tem essa permissão.");
                var profile = await CatalogService.ProfileForWriteAsync(db, id, ct);
                profile.State = "archived";
                prod.Active = false;
                prod.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await hub.PublicChangedAsync(new { area = "catalog", id }, ct);
                return Results.Ok(new { archived = true });
            }
            db.Products.Remove(prod);
            if (await db.ProductProfiles.FirstOrDefaultAsync(p => p.ProductId == id, ct) is { } old) db.ProductProfiles.Remove(old);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "catalog", id }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.ProductsEdit);

        // preço, estoque e "à venda" numa edição só
        admin.MapPatch("/{id}", async (string id, ProductEdit.Change req, HttpContext ctx, FruviDbContext db, IPricingEngine pricing, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (!req.TouchesPrice && !req.TouchesStock) return Results.BadRequest(new { error = "Nada para mudar." });
            if (req.TouchesPrice && !ctx.Can(Permissions.PricesEdit)) return Forbidden("Você não tem permissão para mudar preço ou custo. Nada foi salvo.");
            if (req.TouchesStock && !ctx.Can(Permissions.StockEdit)) return Forbidden("Você não tem permissão para mudar estoque ou disponibilidade. Nada foi salvo.");
            if (req.Price is <= 0m) return Results.BadRequest(new { error = "Coloque um preço maior que zero." });
            var why = "";
            if (req.TouchesPrice)
            {
                if (ChangeReasons.Find(ChangeReasons.Price, ChangeReasons.Given(ctx, req.Reason)) is not { } label) return ChangeReasons.Missing(ChangeReasons.Price);
                why = label;
            }
            if (req.Active == true && await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { Active: false } off)
            {
                if (await CatalogService.GuardActivationAsync(db, off, true, ctx.Can(Permissions.CatalogPublish), ct) is { } blocked)
                    return Results.Json(new { error = blocked.Error + " Nada foi salvo." }, statusCode: blocked.Status);
            }
            if (await ProductEdit.ApplyAsync(db, id, req, why, pricing, ct) is not { } prod) return Results.NotFound();
            await hub.PublicChangedAsync(new { area = "catalog", id, price = prod.Price, active = prod.Active }, ct);
            return Results.Ok(prod);
        });

        admin.MapPatch("/{id}/toggle", async (string id, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (await CatalogService.GuardActivationAsync(db, prod, !prod.Active, ctx.Can(Permissions.CatalogPublish), ct) is { } blocked)
                return Results.Json(new { error = blocked.Error }, statusCode: blocked.Status);
            if (!prod.Active) await CatalogService.ClearStateAsync(db, id, ct);
            prod.Active = !prod.Active;
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "catalog", id, active = prod.Active }, ct);
            return Results.Ok(prod);
        }).RequirePermission(Permissions.StockEdit);

        admin.MapPatch("/{id}/stock", async (string id, UpdateStockRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (req.Quantity is { } quantity) StockControl.Set(prod, quantity);
            else prod.TrackStock = false;
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "catalog", id }, ct);
            return Results.Ok(prod);
        }).RequirePermission(Permissions.StockEdit);

        admin.MapPatch("/{id}/pricing", async (
            string id,
            HttpContext ctx,
            UpdatePricingRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return Results.NotFound();
            if (ChangeReasons.Find(ChangeReasons.Price, ChangeReasons.Given(ctx, req.Reason)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Price);
            db.ChangeReason = why;
            if (req.Cost.HasValue) prod.Cost = Math.Max(0m, req.Cost.Value);
            if (req.MarkupPct.HasValue) prod.MarkupPct = Math.Max(0m, req.MarkupPct.Value);
            if (req.BoxCost.HasValue) prod.BoxCost = req.BoxCost.Value > 0m ? req.BoxCost.Value : null;
            prod.Price = req.Price is > 0m ? Math.Round(req.Price.Value, 2, MidpointRounding.AwayFromZero) : pricing.CalculateRetailPrice(prod.Cost, prod.MarkupPct);
            prod.MarkupPct = Fruvi.Algorithms.Pricing.PricingGuard.StoredMarkup(prod.Price, prod.Cost, prod.MarkupPct);
            prod.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "catalog", id, price = prod.Price }, ct);
            return Results.Ok(prod);
        }).RequirePermission(Permissions.PricesEdit);

        admin.MapPost("/apply-markup", async (
            HttpContext ctx,
            ApplyMarkupRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            if (ChangeReasons.Find(ChangeReasons.Price, ChangeReasons.Given(ctx, req.Reason)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Price);
            db.ChangeReason = why;
            var pct = Math.Clamp(req.GlobalMarkupPct, Product.MinMarkupPct, 300m);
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
            await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(new { updated = products.Count, globalMarkupPct = pct });
        }).RequirePermission(Permissions.PricesEdit);

        app.MapPut("/api/config", async (
            UpdateConfigRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var cfg = await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (cfg is null) { cfg = new AppConfigSetting { Id = 1 }; db.AppConfigSettings.Add(cfg); }

            if (req.MinOrderForFreeShipping.HasValue) cfg.MinOrderForFreeShipping = Math.Max(10m, req.MinOrderForFreeShipping.Value);
            if (req.MinOrderValue is { } least) cfg.MinOrderValue = Math.Clamp(least, 0m, 1_000m);
            if (req.StandardDeliveryFee.HasValue) cfg.StandardDeliveryFee = Math.Max(0m, req.StandardDeliveryFee.Value);
            if (req.AutoDiscountPct.HasValue) cfg.AutoDiscountPct = Math.Clamp(req.AutoDiscountPct.Value, 0m, 50m);
            if (req.GlobalMarkupPct.HasValue) cfg.GlobalMarkupPct = Math.Clamp(req.GlobalMarkupPct.Value, Product.MinMarkupPct, 300m);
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
            if (req.MaxOpenCashOrders.HasValue) cfg.MaxOpenCashOrders = Math.Clamp(req.MaxOpenCashOrders.Value, 1, 20);
            if (req.CashAcceptHours.HasValue) cfg.CashAcceptHours = Math.Clamp(req.CashAcceptHours.Value, 0, 72);
            cfg.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "config" }, ct);
            return Results.Ok(cfg);
        }).RequirePermission(Permissions.ConfigEdit).WithTags("Config").RequireAuthorization("AdminOnly");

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
