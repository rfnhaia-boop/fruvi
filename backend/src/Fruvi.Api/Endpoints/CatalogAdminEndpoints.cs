using System.Text;
using System.Text.Json;
using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Api.Purchasing;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Cadastro, fotos, categorias e inventário do catálogo — só para a equipe.</summary>
public static class CatalogAdminEndpoints
{
    public sealed record StateRequest(string? State);
    public sealed record AssignRequest(string? ProductId, string? Slot, string? Note);
    public sealed record ReviewRequest(string? Status, string? Reason, bool? AiGenerated);
    public sealed record ImageUpload(string? DataUrl, string? FileName, string? Label, bool? AiGenerated);
    public sealed record RestoreRequest(long ChangeId);

    private const int MaxBytes = 7 * 1024 * 1024;

    public static IEndpointRouteBuilder MapCatalogAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/catalog").WithTags("Catálogo").RequireAuthorization("AdminOnly").RequirePermission(Permissions.CatalogView);
        static IResult Fail(CatalogService.Invalid e) => Results.Json(new { error = e.Error }, statusCode: e.Status);
        static IResult Bad(string error) => Results.BadRequest(new { error });
        static Task Changed(IHubContext<FruviHub> hub, CancellationToken ct) => hub.PublicChangedAsync(new { area = "catalog" }, ct);

        group.MapGet("/products", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await CatalogService.RowsAsync(db, ctx.Can(Permissions.CostsView), ct)));

        group.MapGet("/products/{id}", async (string id, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var row = (await CatalogService.RowsAsync(db, ctx.Can(Permissions.CostsView), ct)).FirstOrDefault(r => r.Id == id);
            if (row is null) return Results.NotFound(new { error = "Produto não encontrado." });
            var product = await db.Products.AsNoTracking().FirstAsync(p => p.Id == id, ct);
            var history = await db.ProductImageChanges.AsNoTracking().Where(c => c.ProductId == id).OrderByDescending(c => c.Id).Take(20).ToListAsync(ct);
            var siblings = row.BaseKey.Length == 0 ? [] : await db.ProductProfiles.AsNoTracking().Where(p => p.BaseKey == row.BaseKey && p.ProductId != id)
                .Join(db.Products, p => p.ProductId, x => x.Id, (p, x) => new { x.Id, x.Name, x.Unit, x.Price, x.Active }).ToListAsync(ct);
            // fornecedor e cotação só para quem vê custos
            var costs = ctx.Can(Permissions.CostsView);
            var suppliers = costs ? await db.Suppliers.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct) : null;
            var quote = !costs ? null : await db.PriceListLines.AsNoTracking().Where(l => l.ProductId == id)
                .Join(db.PriceLists.Where(x => x.Status != "cancelled"), l => l.PriceListId, x => x.Id, (l, x) => new { l.Price, l.Unit, x.TableDate, x.Id })
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            return Results.Ok(new { row, product.Description, history, presentations = siblings, suppliers, quote });
        });

        group.MapPatch("/products/{id}", async (string id, JsonElement body, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            try
            {
                if (await CatalogService.SaveProfileAsync(db, id, body, ct) is { } error) return Fail(error);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Outra pessoa mudou essa ficha. Recarregue." }); }
            await Changed(hub, ct);
            return Results.Ok(new { ok = true });
        }).RequirePermission(Permissions.ProductsEdit);

        group.MapPost("/products/{id}/state", async (string id, StateRequest req, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (await CatalogService.SetStateAsync(db, id, req.State ?? "", ctx.Can, ct) is { } error) return Fail(error);
            await Changed(hub, ct);
            return Results.Ok(new { ok = true });
        });

        group.MapPost("/drafts", async (CatalogService.DraftRequest req, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            if (req.LineId is not null && !ctx.Can(Permissions.PriceListsImport))
                return Results.Json(new { error = "Você não tem permissão para usar as tabelas de fornecedor." }, statusCode: 403);
            var (id, error) = await CatalogService.CreateDraftAsync(db, req, ct);
            return error is null ? Results.Ok(new { id }) : Fail(error);
        }).RequirePermission(Permissions.ProductsEdit);

        // linhas de tabela do fornecedor que ainda não viraram produto
        group.MapGet("/unmatched", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var lines = await db.PriceListLines.AsNoTracking().Where(l => l.ProductId == "" && l.Status != "ignored")
                .Join(db.PriceLists.Where(x => x.Status != "cancelled"), l => l.PriceListId, p => p.Id, (l, p) => new { l, p })
                .Join(db.Suppliers, x => x.p.SupplierId, s => s.Id, (x, s) => new { x.l, x.p, Supplier = s.Name })
                .OrderByDescending(x => x.p.Id).ThenBy(x => x.l.Number).Take(100).ToListAsync(ct);
            var costs = ctx.Can(Permissions.CostsView);
            return Results.Ok(lines.Select(x => new
            {
                listId = x.p.Id, lineId = x.l.Id, supplier = x.Supplier, date = x.p.TableDate,
                name = CatalogService.TitleCase(string.Join(' ', new[] { x.l.Name, x.l.Variety, x.l.Grade }.Where(v => v.Length > 0))),
                unit = CatalogService.UnitOf(x.l).Unit, price = costs ? x.l.Price : null
            }));
        }).RequirePermission(Permissions.PriceListsImport);

        group.MapGet("/images", async (FruviDbContext db, CancellationToken ct) =>
        {
            var images = await ImageLibrary.LoadAsync(db, ct);
            var products = await db.Products.AsNoTracking().ToListAsync(ct);
            var profiles = await db.ProductProfiles.AsNoTracking().ToListAsync(ct);
            var users = new Dictionary<string, List<object>>();
            void Use(string key, string id, string name, string unit, bool main)
            {
                if (!users.TryGetValue(key, out var list)) users[key] = list = [];
                list.Add(new { id, name, unit, main });
            }
            foreach (var p in products) Use(ImageLibrary.KeyOf(p), p.Id, p.Name, p.Unit, true);
            foreach (var profile in profiles)
                foreach (var key in profile.SecondaryImages.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    if (products.FirstOrDefault(p => p.Id == profile.ProductId) is { } p) Use(key, p.Id, p.Name, p.Unit, false);
            var duplicated = ImageLibrary.Duplicates(images.Values).SelectMany(g => g).ToHashSet();
            return Results.Ok(new
            {
                images = images.Values.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase).Select(i => new
                {
                    i.Key, i.Origin, i.Url, i.Label, i.Width, i.Height, i.Bytes, i.Status, i.RejectReason, i.AiGenerated, i.Broken, i.LowResolution,
                    i.CreatedBy, i.CreatedAtUtc, i.DecidedBy, i.DecidedAtUtc, duplicated = duplicated.Contains(i.Key),
                    products = users.GetValueOrDefault(i.Key) ?? []
                }),
                withoutImage = products.Where(p => !images.ContainsKey(ImageLibrary.KeyOf(p))).Select(p => new { p.Id, p.Name, p.Unit }),
                awaited = ImageLibrary.StillAwaited(images.Values)
            });
        });

        group.MapPost("/images", async (ImageUpload req, FruviDbContext db, Infrastructure.Storage.IMediaStorageService storage, CancellationToken ct) =>
        {
            var comma = req.DataUrl?.IndexOf(',') ?? -1;
            var text = req.DataUrl is null ? "" : req.DataUrl[(comma + 1)..];
            if (text.Length == 0 || text.Length > MaxBytes * 4 / 3 + 64) return Bad("Envie uma imagem de até 7 MB.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(text); }
            catch (FormatException) { return Bad("Base64 inválido."); }
            if (bytes.Length > MaxBytes || MediaEndpoints.DetectSafeImageContentType(bytes) is null) return Bad("Apenas imagens PNG, JPEG ou WebP de verdade.");
            var saved = await ImageLibrary.SaveAsync(db, storage, bytes, null, req.FileName ?? "foto", ImageLibrary.ReviewGroup, req.Label, req.AiGenerated, ct);
            return saved is null ? Bad("Não consegui abrir essa imagem.") : Results.Ok(saved);
        }).RequirePermission(Permissions.MediaEdit);

        group.MapPost("/images/{key}/assign", async (string key, AssignRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (await ImageLibrary.AssignAsync(db, req.ProductId ?? "", key, req.Slot ?? "main", req.Note, ct) is { } error) return Bad(error);
            await Changed(hub, ct);
            return Results.Ok(new { ok = true });
        }).RequirePermission(Permissions.MediaEdit);

        group.MapPost("/products/{id}/image/restore", async (string id, RestoreRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (await ImageLibrary.RestoreAsync(db, id, req.ChangeId, ct) is { } error) return Bad(error);
            await Changed(hub, ct);
            return Results.Ok(new { ok = true });
        }).RequirePermission(Permissions.MediaEdit);

        group.MapPost("/images/{key}/review", async (string key, ReviewRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            try
            {
                return await ImageLibrary.ReviewAsync(db, key, req.Status ?? "", req.Reason, req.AiGenerated, ct) is { } error
                    ? Bad(error) : Results.Ok(new { ok = true });
            }
            catch (DbUpdateException) { return Results.Conflict(new { error = "Outra pessoa conferiu essa imagem agora. Recarregue." }); }
        }).RequirePermission(Permissions.ImagesApprove);

        group.MapGet("/categories", async (FruviDbContext db, CancellationToken ct) =>
        {
            var counts = await db.Products.AsNoTracking().GroupBy(p => p.Category).Select(g => new { g.Key, n = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.n, ct);
            return Results.Ok((await CatalogService.CategoriesAsync(db, ct)).Select(c => new
            {
                c.Key, c.Name, c.ImageKey, c.Icon, c.Order, c.Visible, c.Featured, c.ParentKey, products = counts.GetValueOrDefault(c.Key)
            }));
        });

        group.MapPost("/categories", async (CatalogService.CategoryRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (await CatalogService.SaveCategoryAsync(db, req, ct) is { } error) return Fail(error);
            await Changed(hub, ct);
            return Results.Ok(new { ok = true });
        }).RequirePermission(Permissions.CategoriesEdit);

        group.MapGet("/searches", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await CatalogService.MissesAsync(db, ct)));

        group.MapGet("/queries", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await CatalogService.QueriesAsync(db, ct)));

        group.MapGet("/inventory.csv", async (HttpContext http, FruviDbContext db, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(await CatalogService.CsvAsync(db, ct))).ToArray(), "text/csv; charset=utf-8", "inventario-fruvi.csv");
        });

        return app;
    }
}
