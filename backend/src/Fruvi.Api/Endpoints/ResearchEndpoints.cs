using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Fruvi.Api.Catalog;
using Fruvi.Api.Purchasing;
using Fruvi.Api.Research;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Central de pesquisa de mercado. Só da equipe. Aceitar pesquisa não dá direito de mudar preço.</summary>
public static class ResearchEndpoints
{
    public sealed record ExportRequest(string? Format, string? Tool);
    public sealed record AgainRequest(List<string>? ItemIds);
    public sealed record FinishRequest(string? Note);
    public sealed record TemplateRequest(int? Id, string? Name, ResearchSetup? Setup);
    public sealed record StrategicRequest(List<string>? ProductIds);
    public sealed record SettingsRequest(int? Version, bool? Paused, string? PauseReason, string? Region, string? City, string? Establishments, int? WantedSources, int? MinIndependent, int? MaxAgeDays,
        int? DueDays, int? QuickLimit, int? BatchSize, decimal? LowRatio, decimal? HighRatio, int? MaxFileKb);

    private static IResult Bad(string error, string? code = null) => Results.BadRequest(new { error, code });
    private static IResult Reply(ResearchOutcome o) => o.Ok ? Results.Ok(new { o.Code, o.Message, data = o.Data })
        : o.Code switch
        {
            "not_found" => Results.NotFound(new { error = o.Message, code = o.Code }),
            "too_big" => Results.Json(new { error = o.Message, code = o.Code }, statusCode: StatusCodes.Status413PayloadTooLarge),
            "closed" or "changed" or "result_conflict" or "wrong_status" or "expired" or "not_exported" or "has_accepted" or "needs_review" => Results.Conflict(new { error = o.Message, code = o.Code, data = o.Data }),
            _ => Results.BadRequest(new { error = o.Message, code = o.Code, data = o.Data })
        };
    private static bool Costs(HttpContext ctx) => ctx.Can(Permissions.PricingView) && ctx.Can(Permissions.CostsView);

    public static IEndpointRouteBuilder MapResearchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/research").WithTags("Research").RequireAuthorization("AdminOnly").RequirePermission(Permissions.ResearchView);
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Outra pessoa mexeu nisso ao mesmo tempo. Recarregue.", code = "changed" }); }
        });
        // pausada: dá para consultar tudo; nada novo entra nem sai
        var work = group.MapGroup("");
        work.AddEndpointFilter(async (context, next) =>
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<FruviDbContext>();
            var settings = await ResearchService.SettingsAsync(db, context.HttpContext.RequestAborted);
            return settings.Paused ? Results.Conflict(new { error = "A central de pesquisas está pausada. A loja segue normal.", code = "paused" }) : await next(context);
        });

        group.MapGet("/", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await ResearchReports.ListAsync(db, ct)));
        group.MapGet("/coverage", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await ResearchReports.CoverageAsync(db, ct)));
        group.MapGet("/setup", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var settings = await ResearchService.SettingsAsync(db, ct);
            var templates = await db.ResearchTemplates.AsNoTracking().Where(t => t.Active).OrderBy(t => t.Name).ToListAsync(ct);
            return Results.Ok(new
            {
                settings, products = await ResearchSelection.ProductsAsync(db, settings, Costs(ctx), ct),
                categories = (await CatalogService.CategoriesAsync(db, ct)).ToDictionary(c => c.Key, c => c.Name),
                models = ResearchSelection.Models.Select(m => new { key = m.Key, label = m.Label, text = m.Text }), tools = ResearchContract.Tools.Select(t => new { key = t.Key, label = t.Label }),
                templates = templates.Select(t => new { t.Id, t.Name, t.Model, t.UpdatedBy, t.UpdatedAtUtc, setup = JsonSerializer.Deserialize<JsonElement>(t.SetupJson) }),
                can = new { request = ctx.Can(Permissions.ResearchRequest), import = ctx.Can(Permissions.ResearchImport), approve = ctx.Can(Permissions.ResearchApprove), costs = Costs(ctx), prices = ctx.Can(Permissions.PricingApprove) }
            });
        });
        group.MapGet("/trace/{recommendationId:int}", async (int recommendationId, FruviDbContext db, CancellationToken ct) =>
            await ResearchReports.TraceAsync(db, recommendationId, ct) is { } trace ? Results.Ok(trace) : Results.NotFound(new { error = "Sugestão não encontrada." })).RequirePermission(Permissions.PricingView);
        group.MapGet("/{id}", async (string id, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            await ResearchReports.DetailAsync(db, id, Costs(ctx), ct) is { } detail ? Results.Ok(detail) : Results.NotFound(new { error = "Pesquisa não encontrada." }));
        // o arquivo como chegou, sempre como download
        group.MapGet("/{id}/imports/{importId:int}/file", async (string id, int importId, FruviDbContext db, CancellationToken ct) =>
            await db.ResearchImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == importId && i.RequestId == id, ct) is { } import
                ? Results.File(Encoding.UTF8.GetBytes(import.Payload), "application/json", $"resultado-{id}-{importId}.json") : Results.NotFound(new { error = "Arquivo não encontrado." }));

        work.MapPost("/", async (ResearchSetup req, HttpContext ctx, FruviDbContext db, CancellationToken ct) => Reply(await ResearchService.CreateAsync(db, req, Costs(ctx), ct))).RequirePermission(Permissions.ResearchRequest);
        work.MapPost("/{id}/export", async (string id, ExportRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var format = req.Format ?? "json";
            if (format is not ("json" or "prompt" or "zip")) return Bad("Formato desconhecido.");
            if (format == "prompt" && !ResearchContract.Tools.Any(t => t.Key == (req.Tool ?? "universal"))) return Bad("Ferramenta desconhecida.");
            var outcome = await ResearchService.ExportAsync(db, id, ct);
            if (!outcome.Ok) return Reply(outcome);
            var file = (RequestFile)outcome.Data!;
            return format switch
            {
                "prompt" => Results.Ok(new { text = ResearchContract.Prompt(file, req.Tool ?? "universal", PriceListService.Today), products = file.Items.Length }),
                "zip" => Results.File(ResearchContract.Zip(file, PriceListService.Today), "application/zip", $"pesquisa-{id}.zip"),
                _ => Results.File(Encoding.UTF8.GetBytes(ResearchContract.Json(file)), "application/json", $"pedido-{id}.json")
            };
        }).RequirePermission(Permissions.ResearchRequest);
        work.MapPost("/{id}/result", async (string id, HttpContext ctx, FruviDbContext db, ResearchSignal signal, CancellationToken ct) =>
        {
            var limit = (await ResearchService.SettingsAsync(db, ct)).MaxFileKb * 1024;
            if (ctx.Request.ContentLength > limit) return Reply(new ResearchOutcome(false, "too_big", $"O arquivo passa de {limit / 1024} KB."));
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            for (int read; (read = await ctx.Request.Body.ReadAsync(chunk, ct)) > 0;)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > limit) return Reply(new ResearchOutcome(false, "too_big", $"O arquivo passa de {limit / 1024} KB."));
            }
            var outcome = await ResearchService.ReceiveAsync(db, id, buffer.ToArray(), ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ct);
            if (outcome.Code == "received") signal.Ring();
            return Reply(outcome);
        }).RequirePermission(Permissions.ResearchImport);
        work.MapPost("/{id}/decide", async (string id, ResearchService.DecideRequest req, FruviDbContext db, CancellationToken ct) => Reply(await ResearchService.DecideAsync(db, id, req, ct))).RequirePermission(Permissions.ResearchApprove);
        work.MapPatch("/{id}/findings/{findingId:int}", async (string id, int findingId, ResearchService.CorrectRequest req, FruviDbContext db, CancellationToken ct) =>
            Reply(await ResearchService.CorrectAsync(db, id, findingId, req, ct))).RequirePermission(Permissions.ResearchApprove);
        work.MapPost("/{id}/again", async (string id, AgainRequest req, HttpContext ctx, FruviDbContext db, CancellationToken ct) => Reply(await ResearchService.AgainAsync(db, id, req.ItemIds, Costs(ctx), ct))).RequirePermission(Permissions.ResearchRequest);
        work.MapPost("/{id}/cancel", async (string id, FinishRequest req, FruviDbContext db, CancellationToken ct) => Reply(await ResearchService.FinishAsync(db, id, true, req.Note, ct))).RequirePermission(Permissions.ResearchRequest);
        work.MapPost("/{id}/close", async (string id, FinishRequest req, FruviDbContext db, CancellationToken ct) => Reply(await ResearchService.FinishAsync(db, id, false, req.Note, ct))).RequirePermission(Permissions.ResearchApprove);

        group.MapPost("/templates", async (TemplateRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var name = ResearchContract.Clean(req.Name, 60);
            if (name.Length == 0) return Bad("Dê um nome ao modelo.");
            if (req.Setup is null) return Bad("Modelo vazio.");
            var json = JsonSerializer.Serialize(req.Setup, ResearchContract.Web);
            if (json.Length > 20_000) return Bad("Modelo grande demais.");
            var template = req.Id is { } id ? await db.ResearchTemplates.FirstOrDefaultAsync(t => t.Id == id && t.Active, ct) : new ResearchTemplate();
            if (template is null) return Results.NotFound(new { error = "Modelo não encontrado." });
            (template.Name, template.Model, template.SetupJson, template.UpdatedBy, template.UpdatedAtUtc) = (name, req.Setup.Model ?? "custom", json, db.Actor, DateTime.UtcNow);
            if (req.Id is null) db.ResearchTemplates.Add(template);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { template.Id });
        }).RequirePermission(Permissions.ResearchRequest);
        group.MapDelete("/templates/{id:int}", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            if (await db.ResearchTemplates.FirstOrDefaultAsync(t => t.Id == id && t.Active, ct) is not { } template) return Results.NotFound(new { error = "Modelo não encontrado." });
            (template.Active, template.UpdatedBy, template.UpdatedAtUtc) = (false, db.Actor, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.ResearchRequest);

        group.MapPut("/strategic", async (StrategicRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var ids = (req.ProductIds ?? []).Distinct().Take(200).ToList();
            var known = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
            if (known.Count != ids.Count) return Bad("Produto não encontrado.");
            var s = await Settings(db, ct);
            s.StrategicProducts = string.Join(',', ids);
            return await Save(db, s, ct);
        }).RequirePermission(Permissions.ResearchRequest);

        group.MapPatch("/settings", async (SettingsRequest req, FruviDbContext db, ResearchSignal signal, CancellationToken ct) =>
        {
            var s = await Settings(db, ct);
            if (req.Version is { } v && v != s.Version && db.Entry(s).State != EntityState.Added) return Results.Conflict(new { error = "As configurações mudaram. Recarregue.", code = "changed" });
            int wanted = req.WantedSources ?? s.WantedSources, min = req.MinIndependent ?? s.MinIndependent, age = req.MaxAgeDays ?? s.MaxAgeDays, due = req.DueDays ?? s.DueDays, size = req.BatchSize ?? s.BatchSize;
            if (ResearchService.Limits(wanted, min, age, due, size) is { } wrong) return Bad(wrong);
            if (req.QuickLimit is < 1 or > 50) return Bad("Pesquisa rápida: de 1 a 50 produtos.");
            if (req.LowRatio is <= 0m or >= 1m) return Bad("O limite de preço baixo vai de 0,01 a 0,99.");
            if (req.HighRatio is <= 1m or > 20m) return Bad("O limite de preço alto vai de 1,01 a 20.");
            if (req.MaxFileKb is < 16 or > 8192) return Bad("Tamanho do arquivo: de 16 a 8192 KB.");
            string Text(string? value, string now, int max) => value is null ? now : ResearchContract.Clean(value, max);
            (s.Region, s.City, s.Establishments) = (Text(req.Region, s.Region, 80), Text(req.City, s.City, 60), Text(req.Establishments, s.Establishments, 1000));
            if (s.Region.Length == 0 || s.City.Length == 0) return Bad("Informe a região e o município.");
            (s.WantedSources, s.MinIndependent, s.MaxAgeDays, s.DueDays, s.BatchSize, s.QuickLimit) = (wanted, min, age, due, size, req.QuickLimit ?? s.QuickLimit);
            (s.LowRatio, s.HighRatio, s.MaxFileKb) = (req.LowRatio ?? s.LowRatio, req.HighRatio ?? s.HighRatio, req.MaxFileKb ?? s.MaxFileKb);
            if (req.Paused is { } paused) (s.Paused, s.PauseReason) = (paused, paused ? ResearchContract.Clean(req.PauseReason, 200) : "");
            var result = await Save(db, s, ct);
            if (req.Paused == false) signal.Ring();
            return result;
        }).RequirePermission(Permissions.ResearchApprove);

        return app;

        static async Task<ResearchSettings> Settings(FruviDbContext db, CancellationToken ct)
        {
            var s = await db.ResearchSettings.FirstOrDefaultAsync(ct);
            if (s is null) db.ResearchSettings.Add(s = new ResearchSettings());
            return s;
        }
        static async Task<IResult> Save(FruviDbContext db, ResearchSettings s, CancellationToken ct)
        {
            if (db.Entry(s).State != EntityState.Added) s.Version++;
            (s.UpdatedBy, s.UpdatedAtUtc) = (db.Actor, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.Ok(s);
        }
    }
}
