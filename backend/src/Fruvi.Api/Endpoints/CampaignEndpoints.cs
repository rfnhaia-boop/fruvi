using Fruvi.Api.Auth;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class CampaignEndpoints
{
    public sealed record UpsertCampaignRequest(
        string? Id,
        string Eyebrow,
        string Title,
        string Subtitle,
        string Cta,
        string? Tone,
        string? ImgKey,
        string? ActionScript,
        bool Active = true,
        decimal DiscountPct = 0m,
        IReadOnlyCollection<string>? ProductIds = null,
        string? ProductIdsCsv = null
    );

    public sealed record UpdateCampaignProductsRequest(
        decimal DiscountPct,
        IReadOnlyCollection<string>? ProductIds
    );

    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/campaigns").WithTags("Campaigns");
        var admin = app.MapGroup("/api/campaigns").WithTags("Campaigns").RequireAuthorization("AdminOnly");

        // campanha desligada (a que ainda vai sair) só a equipe vê
        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Campaigns.AsNoTracking().Where(c => ctx.IsFruviAdmin() || c.Active).OrderBy(c => c.SortOrder).ToListAsync(ct)));

        admin.MapPost("/", async (
            UpsertCampaignRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Title))
                return Results.BadRequest(new { error = "Título da campanha é obrigatório." });

            var id = string.IsNullOrWhiteSpace(req.Id) ? $"camp-{Guid.NewGuid():N}"[..12] : req.Id.Trim();
            var camp = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (camp is null)
            {
                var maxOrder = await db.Campaigns.Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? 0;
                camp = new Campaign { Id = id, SortOrder = maxOrder + 1 };
                db.Campaigns.Add(camp);
            }

            camp.Eyebrow = string.IsNullOrWhiteSpace(req.Eyebrow) ? "CAMPANHA FRUVI" : req.Eyebrow.Trim().ToUpperInvariant();
            camp.Title = req.Title.Trim();
            camp.Subtitle = req.Subtitle?.Trim() ?? string.Empty;
            camp.Cta = string.IsNullOrWhiteSpace(req.Cta) ? "Explorar agora" : req.Cta.Trim();
            camp.Tone = string.IsNullOrWhiteSpace(req.Tone) ? "dark" : req.Tone.Trim();
            camp.ImgKey = string.IsNullOrWhiteSpace(req.ImgKey) ? "campFeira" : req.ImgKey.Trim();
            camp.DiscountPct = Math.Clamp(req.DiscountPct, 0m, 90m);
            if (req.ProductIds is not null)
            {
                var cleanIds = req.ProductIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);
                camp.ProductIdsCsv = string.Join(",", cleanIds);
            }
            else if (req.ProductIdsCsv is not null)
            {
                camp.ProductIdsCsv = req.ProductIdsCsv.Trim();
            }
            var hasPromoProducts = !string.IsNullOrWhiteSpace(camp.ProductIdsCsv);
            camp.ActionScript = hasPromoProducts
                ? $"ddOpenCampaignPromo('{camp.Id}')"
                : SafeActionScript(req.ActionScript);
            camp.Active = req.Active;

            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "campaigns", id = camp.Id }, ct);
            return Results.Ok(camp);
        }).RequirePermission(Permissions.CampaignsEdit);

        admin.MapPatch("/{id}/products", async (
            string id,
            UpdateCampaignProductsRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var camp = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (camp is null) return Results.NotFound();
            camp.DiscountPct = Math.Clamp(req.DiscountPct, 0m, 90m);
            var cleanIds = (req.ProductIds ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);
            camp.ProductIdsCsv = string.Join(",", cleanIds);
            if (!string.IsNullOrWhiteSpace(camp.ProductIdsCsv))
                camp.ActionScript = $"ddOpenCampaignPromo('{camp.Id}')";
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "campaigns", id = camp.Id }, ct);
            return Results.Ok(camp);
        }).RequirePermission(Permissions.CampaignsEdit);

        admin.MapPatch("/{id}/toggle", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var camp = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (camp is null) return Results.NotFound();
            camp.Active = !camp.Active;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "campaigns", id = camp.Id, active = camp.Active }, ct);
            return Results.Ok(camp);
        }).RequirePermission(Permissions.CampaignsEdit);

        admin.MapDelete("/{id}", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var camp = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (camp is null) return Results.NotFound();
            db.Campaigns.Remove(camp);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "campaigns", deleted = id }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.CampaignsEdit);

        return app;
    }

    // O front executa ActionScript como onclick: só aceitamos as chamadas conhecidas do app (bloqueia XSS armazenado).
    private static readonly System.Text.RegularExpressions.Regex SafeActionRegex = new(
        @"^dd(OpenList|OpenMoment|OpenCampaignPromo|OpenCategory)\(\s*('[\w\s\-À-ÿ]*'|null)(\s*,\s*('[\w\s\-À-ÿ]*'|null)){0,3}\s*\)$",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string SafeActionScript(string? raw)
    {
        const string fallback = "ddOpenList('all', null, 'Tudo da feira')";
        var s = raw?.Trim();
        return !string.IsNullOrEmpty(s) && s.Length <= 120 && SafeActionRegex.IsMatch(s) ? s : fallback;
    }
}
