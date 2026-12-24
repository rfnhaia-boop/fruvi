using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;

namespace Fruvi.Api.Endpoints;

/// <summary>Venda sob demanda e disponibilidade no fornecedor. Só a equipe.</summary>
public static class SupplyEndpoints
{
    public sealed record ModeRequest(string? Mode, bool Confirm = false);
    public sealed record ProductModeRequest(List<string>? Ids, string? Mode, string? Reason);
    public sealed record NoticeRequest(List<string>? Ids, string? State, decimal? Quantity, DateTime? UntilUtc, string? Reason);
    public sealed record DecideRequest(string? Decision);

    public static IEndpointRouteBuilder MapSupplyEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/supply").WithTags("Supply").RequireAuthorization("AdminOnly");

        g.MapGet("", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await Supply.PanelAsync(db, ct))).RequirePermission(Permissions.ProductsView);
        g.MapGet("/products/{id}/history", async (string id, FruviDbContext db, CancellationToken ct) => Results.Ok(await Supply.HistoryAsync(db, id, ct))).RequirePermission(Permissions.ProductsView);

        g.MapGet("/mode/preview", async (string? mode, FruviDbContext db, CancellationToken ct) =>
        {
            if (ModeError(mode) is { } error) return error;
            var (current, changes, total, exceptions) = await Supply.PreviewAsync(db, mode!, ct);
            return Results.Ok(new { current, mode, total, exceptions, changes });
        }).RequirePermission(Permissions.ProductsView);

        // vale para a loja inteira: precisa ter visto a prévia e confirmar
        g.MapPut("/mode", async (ModeRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (ModeError(r.Mode) is { } error) return error;
            if (!r.Confirm) return Results.Conflict(new { error = "Veja a prévia e confirme.", code = "confirm" });
            var changed = await Supply.SetModeAsync(db, r.Mode!, ct);
            await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(new { mode = r.Mode, changed });
        }).RequirePermission(Permissions.ConfigEdit).RequirePermission(Permissions.StockEdit);

        g.MapPost("/products/mode", async (ProductModeRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (r.Mode is not "" && ModeError(r.Mode) is { } error) return error;
            if (string.IsNullOrWhiteSpace(r.Reason)) return Bad("Escreva o motivo.");
            if (Ids(r.Ids) is not { } ids) return Bad($"Escolha de 1 a {Supply.MaxBatch} produtos.");
            return await Done(await Supply.SetProductModeAsync(db, ids, r.Mode!, r.Reason.Trim(), ct), hub, ct);
        }).RequirePermission(Permissions.StockEdit);

        g.MapPost("/products/availability", async (NoticeRequest r, HttpContext http, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (Ids(r.Ids) is not { } ids) return Bad($"Escolha de 1 a {Supply.MaxBatch} produtos.");
            var notice = new Supply.Notice(r.State ?? "", r.Quantity, r.UntilUtc?.ToUniversalTime(), r.Reason);
            if (Supply.Check(notice, DateTime.UtcNow) is { } error) return Bad(error);
            return await Done(await Supply.SetAsync(db, ids, notice, db.Actor, ct), hub, ct);
        }).RequirePermission(Permissions.StockEdit);

        g.MapPost("/checks/{id:int}", async (int id, DecideRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            r.Decision is not ("keep" or Supply.Unavailable) ? Bad("Escolha entre continuar vendendo e marcar indisponível.")
                : await Done(await Supply.DecideAsync(db, id, r.Decision, db.Actor, ct), hub, ct)).RequirePermission(Permissions.StockEdit);

        return app;
    }

    private static IResult Bad(string error) => Results.BadRequest(new { error });

    private static IResult? ModeError(string? mode) => mode switch
    {
        "own" or "on_demand" => null,
        "hybrid" => Bad("O modo híbrido ainda não está pronto."),
        _ => Bad("Escolha entre sob demanda e estoque próprio.")
    };

    private static List<string>? Ids(List<string>? ids) => (ids ?? []).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().ToList() is { Count: > 0 and <= Supply.MaxBatch } l ? l : null;

    private static async Task<IResult> Done(string? error, IHubContext<FruviHub> hub, CancellationToken ct)
    {
        if (error is not null) return Results.Conflict(new { error });
        await hub.PublicChangedAsync(new { area = "catalog" }, ct);
        return Results.NoContent();
    }
}
