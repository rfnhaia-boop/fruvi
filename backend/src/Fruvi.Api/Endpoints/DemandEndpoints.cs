using System.Globalization;
using System.Text;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Suppliers;
using Fruvi.Api.Team;
using Fruvi.Domain.Enums;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Demanda do dia, listas ao fornecedor, trocas de item e pagamento atrasado.</summary>
public static class DemandEndpoints
{
    public sealed record ListRequest(string? Day, int SupplierId);
    public sealed record StatusRequest(string? Status);
    public sealed record ShortageRequest(int LineId, string? Reason, int? Available);
    public sealed record ReduceRequest(int Quantity);
    public sealed record AnswerRequest(bool Accept, string? Channel = null, string? Note = null);
    public sealed record ReopenRequest(string? Day = null, string? Slot = null, bool AcceptCoupon = false);

    public static IEndpointRouteBuilder MapDemandEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/demand").WithTags("Demand").RequireAuthorization("AdminOnly");
        g.MapGet("/days", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await Demand.DaysAsync(db, ct))).RequirePermission(Permissions.OrdersView);
        g.MapGet("", async (string? day, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            Day(day) is not { } d ? Bad("Dia inválido.") : Results.Ok(await Demand.DayAsync(db, d, ctx.Can(Permissions.CostsView), ct))).RequirePermission(Permissions.OrdersView);

        g.MapPost("/lists", async (ListRequest r, FruviDbContext db, CancellationToken ct) =>
        {
            if (Day(r.Day) is not { } day) return Bad("Dia inválido.");
            var (list, error) = await Demand.CreateListAsync(db, day, r.SupplierId, ct);
            return list is null ? Results.Conflict(new { error }) : Results.Ok(await Demand.SheetAsync(db, list.Id, ct));
        }).RequirePermission(Permissions.OrdersOperate);

        g.MapGet("/lists/{id:int}", async (int id, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return await Demand.SheetAsync(db, id, ct) is { } sheet ? Results.Ok(sheet) : Results.NotFound();
        }).RequirePermission(Permissions.OrdersView);

        g.MapGet("/lists/{id:int}/csv", async (int id, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            if (await Demand.SheetAsync(db, id, ct) is not { } sheet) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Demand.Csv(sheet))], "text/csv; charset=utf-8", $"fruvi-{sheet.Day}-lista-{sheet.Number}.csv");
        }).RequirePermission(Permissions.OrdersView);

        g.MapPost("/lists/{id:int}/status", async (int id, StatusRequest r, FruviDbContext db, CancellationToken ct) =>
            r.Status is not ("sent" or "void") ? Bad("Situação inválida.")
                : await Demand.CloseListAsync(db, id, r.Status, ct) is { } error ? Results.Conflict(new { error }) : Results.NoContent()).RequirePermission(Permissions.OrdersOperate);

        // ---------- falta e troca, lado da equipe ----------

        var team = app.MapGroup("/api/team").WithTags("OrderChanges").RequireAuthorization("AdminOnly");

        team.MapPost("/orders/{id}/shortages", async (string id, ShortageRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Done(db, hub, id, await OrderChanges.ReportAsync(db, id, r.LineId, r.Reason, r.Available, ct), ct)).RequirePermission(Permissions.OrdersOperate);

        team.MapPost("/faltas/{id:int}/diminuir", async (int id, ReduceRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var problem = await OrderChanges.ReduceAsync(db, id, r.Quantity, ct);
            return await Done(db, hub, await db.SupplierShortages.AsNoTracking().Where(f => f.Id == id).Select(f => f.OrderId).FirstOrDefaultAsync(ct), problem, ct);
        }).RequirePermission(Permissions.OrdersCancel);

        team.MapPost("/orders/{id}/changes", async (string id, OrderChanges.Proposal r, HttpContext ctx, FruviDbContext db, IPricingEngine pricing, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var (change, problem) = await OrderChanges.ProposeAsync(db, id, r, pricing, ct);
            if (change is null) return Fail(problem!);
            await NotifyAsync(db, hub, id, ct);
            return Results.Ok(OrderChanges.ForTeam(change, ctx.Can(Permissions.CostsView), true));
        }).RequirePermission(Permissions.OrdersCancel);

        // a resposta veio por fora do aplicativo: precisa dizer por onde e o que o cliente falou
        team.MapPost("/changes/{id:int}/answer", async (int id, AnswerRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var note = r.Note?.Trim() ?? "";
            if (!OrderChanges.Channels.Contains(r.Channel)) return Bad("Diga se o cliente respondeu por WhatsApp ou telefone.");
            if (note.Length < 3) return Bad("Escreva o que o cliente respondeu.");
            return await Done(db, hub, await OrderOf(db, id, ct), await OrderChanges.AnswerAsync(db, id, r.Accept, r.Channel!, note, null, ct), ct);
        }).RequirePermission(Permissions.OrdersCancel);

        team.MapPost("/changes/{id:int}/withdraw", async (int id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Done(db, hub, await OrderOf(db, id, ct), await OrderChanges.WithdrawAsync(db, id, ct), ct)).RequirePermission(Permissions.OrdersCancel);

        // ---------- lado do cliente ----------

        app.MapGet("/api/orders/changes", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var me = ctx.GetFruviUserId();
            var list = await (from c in db.OrderChanges.AsNoTracking()
                              join o in db.Orders.AsNoTracking() on c.OrderId equals o.Id
                              where o.UserId == me && c.Status != "cancelled" && (c.Status == "applied" || o.Stage == OrderStage.Agendado || o.Stage == OrderStage.Separacao)
                              orderby c.Id descending
                              select c).Take(100).ToListAsync(ct);
            return Results.Ok(list.Select(OrderChanges.ForCustomer));
        }).WithTags("OrderChanges").RequireAuthorization("Customer");

        app.MapPost("/api/orders/changes/{id:int}/answer", async (int id, AnswerRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Done(db, hub, await OrderOf(db, id, ct), await OrderChanges.AnswerAsync(db, id, r.Accept, "app", "", ctx.GetFruviUserId(), ct), ct)).WithTags("OrderChanges").RequireAuthorization("Customer");

        // ---------- pago depois do prazo ----------

        app.MapGet("/api/orders/late-payments", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await LatePayments.OpenAsync(db, ct))).WithTags("Payments").RequirePermission(Permissions.OrdersView).RequireAuthorization("AdminOnly");
        app.MapPost("/api/orders/{id}/reopen", async (string id, ReopenRequest? r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var result = await LatePayments.ReopenAsync(db, id, r?.Day, r?.Slot, r?.AcceptCoupon ?? false, ct);
            if (!result.Ok) return result.Code == "not_found" ? Results.NotFound(new { error = result.Error }) : Results.Conflict(new { error = result.Error, code = result.Code, problems = result.Problems ?? [] });
            await NotifyAsync(db, hub, id, ct);
            await hub.StockChangedAsync(ct);
            return Results.NoContent();
        }).WithTags("Payments").RequirePermission(Permissions.OrdersCancel).RequireAuthorization("AdminOnly");

        return app;
    }

    private static IResult Bad(string error) => Results.BadRequest(new { error });
    private static string? Day(string? day) => DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? day : null;
    private static Task<string?> OrderOf(FruviDbContext db, int changeId, CancellationToken ct) => db.OrderChanges.AsNoTracking().Where(c => c.Id == changeId).Select(c => c.OrderId).FirstOrDefaultAsync(ct);

    private static IResult Fail(OrderChanges.Problem p) => p.Code switch
    {
        "not_found" => Results.NotFound(new { error = p.Error, code = p.Code }),
        "invalid" or "reason" or "label" or "product" => Results.BadRequest(new { error = p.Error, code = p.Code }),
        _ => Results.Conflict(new { error = p.Error, code = p.Code })
    };

    private static async Task NotifyAsync(FruviDbContext db, IHubContext<FruviHub> hub, string id, CancellationToken ct)
    {
        if (await db.Orders.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.UserId, o.Stage }).FirstOrDefaultAsync(ct) is { } o)
            await hub.PrivateChangedAsync(o.UserId, new { area = "orders", id, stage = (int)o.Stage }, ct);
    }

    private static async Task<IResult> Done(FruviDbContext db, IHubContext<FruviHub> hub, string? orderId, OrderChanges.Problem? problem, CancellationToken ct)
    {
        if (problem is not null) return Fail(problem);
        if (orderId is not null) await NotifyAsync(db, hub, orderId, ct);
        return Results.NoContent();
    }
}
