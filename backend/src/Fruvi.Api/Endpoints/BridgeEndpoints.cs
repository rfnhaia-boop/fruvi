using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Auth;
using Fruvi.Api.Bridge;
using Fruvi.Api.Hubs;
using Microsoft.AspNetCore.SignalR;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>M1 — Conexão com o motor de agentes (Desk › Agentes › Conexão).</summary>
public static class BridgeEndpoints
{
    public static IEndpointRouteBuilder MapBridgeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/bridge").RequireAuthorization("AdminOnly");

        group.MapGet("/status", async (AgentsBridge bridge, FruviDbContext db, CancellationToken ct) =>
        {
            var cfg = bridge.Configuration();
            var states = await db.Set<BridgeSyncState>().AsNoTracking().ToListAsync(ct);
            var names = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var o = bridge.Options;
            var run = bridge.Run;
            // semáforo: green = último envio sem erro e motor vivo; yellow = configurado mas com rejeições/sem envio; red = erro; grey = desligado
            string light = cfg == "off" ? "grey" : cfg != "ready" ? "red"
                : run is null || run.State == "running" ? "yellow"
                : run.State == "error" || run.Errors > 0 ? "red"
                : run.Rejected > 0 || run.Skipped > 0 ? "yellow" : "green";
            return Results.Ok(new
            {
                light,
                configuration = cfg,
                engine = bridge.LastHealth,
                tenant = cfg == "off" ? null : o.Tenant,
                region = o.Region,
                host = Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var u) ? u.Host : null,
                declared = new { o.FulfillmentCostCents, o.VariableFeeBps, o.SalesWindowDays },
                run,
                lastOkUtc = states.Max(s => s.LastOkUtc),
                stockSynced = false,
                stockNote = "Estoque não é enviado: o Fruvi ainda não tem lotes com validade, e o motor recusa estoque sem validade real.",
                products = states.OrderBy(s => s.Status == "ok" ? 1 : 0).ThenBy(s => s.ProductId).Select(s => new
                {
                    s.ProductId, name = names.GetValueOrDefault(s.ProductId), s.Status, s.Detail, s.OfferVersion, s.SalesVersion, s.LastAttemptUtc, s.LastOkUtc
                })
            });
        }).RequirePermission(Permissions.AgentsManage);

        group.MapPost("/ping", async (AgentsBridge bridge, CancellationToken ct) => Results.Ok(new { engine = await bridge.Ping(ct), configuration = bridge.Configuration() })).RequirePermission(Permissions.AgentsManage);

        group.MapPost("/sync", async (AgentsBridge bridge, FruviDbContext db) =>
        {
            if ((await AgentsInbox.Control(db)).Paused) return Results.Conflict(new { error = "bridge_paused" });
            var cfg = bridge.Configuration();
            if (cfg != "ready") return Results.Conflict(new { error = "bridge_" + cfg });
            return bridge.Start() ? Results.Accepted("/api/bridge/status", new { started = true }) : Results.Conflict(new { error = "sync_in_progress" });
        }).RequirePermission(Permissions.AgentsManage);


        // ---- M3: caixa de aprovação, chave geral e auditoria ----
        group.MapGet("/inbox", async (FruviDbContext db, CancellationToken ct) =>
        {
            var now = DateTime.UtcNow;
            var expired = await db.AgentProposals.Where(x => x.Status == "pending" && x.ExpiresAtUtc <= now).ToListAsync(ct);
            foreach (var e in expired) { e.Status = "expired"; e.Detail = "proposal_expired"; e.DecidedAtUtc = now; }
            if (expired.Count > 0) await db.SaveChangesAsync(ct);
            var names = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var props = (await db.AgentProposals.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).Take(40).ToListAsync(ct))
                .OrderBy(x => x.Status == "pending" ? 0 : 1).ThenByDescending(x => x.CreatedAtUtc)
                .Select(x => new { x.Id, x.ProductId, name = names.GetValueOrDefault(x.ProductId), x.Source, x.CurrentPriceCents, x.ProposedPriceCents, x.CostCents, x.Note, x.Status, x.Detail, x.CreatedAtUtc, x.ExpiresAtUtc, x.CreatedBy, x.DecidedBy, x.DecidedAtUtc });
            var control = await AgentsInbox.Control(db);
            var audit = await db.BridgeAudit.AsNoTracking().OrderByDescending(a => a.Id).Take(30).ToListAsync(ct);
            return Results.Ok(new { paused = control.Paused, pausedReason = control.Reason, pausedBy = control.ChangedBy, pausedAtUtc = control.Paused ? control.ChangedAtUtc : (DateTime?)null, proposals = props,
                audit = audit.Select(a => new { a.AtUtc, a.Actor, a.Event, a.ProductId, name = names.GetValueOrDefault(a.ProductId), a.Detail }) });
        }).RequirePermission(Permissions.AgentsManage);

        group.MapPost("/control", async (HttpContext ctx, ControlDto dto, AgentsInbox inbox, FruviDbContext db) =>
            Results.Ok(new { paused = await inbox.SetPaused(db, Actor(ctx), dto.Paused, dto.Reason) })).RequirePermission(Permissions.AgentsManage);

        group.MapPost("/proposals", async (HttpContext ctx, ProposeDto dto, AgentsInbox inbox, FruviDbContext db) =>
            Reply(await inbox.Propose(db, Actor(ctx), dto.ProductId ?? "", BridgeMapping.Cents(dto.Price), dto.Note))).RequirePermission(Permissions.AgentsManage);

        group.MapPost("/proposals/{id}/approve", async (HttpContext ctx, string id, AgentsInbox inbox, FruviDbContext db, IHubContext<FruviHub> hub) =>
        {
            var r = await inbox.Approve(db, Actor(ctx), id);
            if (r.Ok) await hub.PublicChangedAsync(new { area = "catalog", id = r.Proposal!.ProductId });
            return Reply(r);
        }).RequirePermission(Permissions.PricesEdit);

        group.MapPost("/proposals/{id}/reject", async (HttpContext ctx, string id, AgentsInbox inbox, FruviDbContext db) => Reply(await inbox.Reject(db, Actor(ctx), id))).RequirePermission(Permissions.PricesEdit);

        return app;
    }

    public sealed record ControlDto(bool Paused, string? Reason);
    public sealed record ProposeDto(string? ProductId, decimal Price, string? Note);
    private static string Actor(HttpContext ctx) => ctx.GetFruviUserId() is { Length: > 0 } u ? u : "admin";
    private static IResult Reply(InboxResult r) => r.Ok
        ? Results.Ok(new { ok = true, proposal = r.Proposal })
        : Results.Json(new { error = r.Code, proposal = r.Proposal }, statusCode: r.Status);
}