using System.Globalization;
using Fruvi.Api.Catalog;
using Fruvi.Api.Hubs;
using Fruvi.Api.Orders;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Vitrines da página inicial e calendário de entrega. Só a equipe.</summary>
public static class StoreSetupEndpoints
{
    public sealed record CalendarRequest(int Version, List<int>? Weekdays, int? DaysAhead, int? MinLeadDays, string? OrderUntil, bool Confirm = false);
    public sealed record SlotCapacity(string Id, int Capacity);
    public sealed record ExceptionRequest(string? Date, string? Kind, string? Name, List<SlotCapacity>? Slots, string? OrderUntil, int? Version, bool Confirm = false);

    public static IEndpointRouteBuilder MapStoreSetupEndpoints(this IEndpointRouteBuilder app)
    {
        var shelves = app.MapGroup("/api/storefront").WithTags("Storefront").RequireAuthorization("AdminOnly");
        shelves.MapGet("", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await Shelves.PanelAsync(db, ct))).RequirePermission(Permissions.CampaignsEdit);
        shelves.MapPut("", async (Shelves.Change req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var (saved, error, conflict) = await Shelves.SaveAsync(db, req, ct);
            if (saved is null) return conflict ? Results.Conflict(new { error }) : Results.BadRequest(new { error });
            await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(new { saved.Version });
        }).RequirePermission(Permissions.CampaignsEdit);

        var delivery = app.MapGroup("/api/delivery/calendar").WithTags("Delivery").RequireAuthorization("AdminOnly");
        delivery.MapGet("", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await ViewAsync(db, ct))).RequirePermission(Permissions.DeliveryEdit);

        delivery.MapPut("", (CalendarRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) => ApplyAsync(db, hub, req.Confirm, async () =>
        {
            if (req.Weekdays is { } week && (week.Count == 0 || week.Any(d => d is < 0 or > 6))) return "Escolha pelo menos um dia da semana.";
            if (req.DaysAhead is < 1 or > 30) return "O cliente pode escolher de 1 a 30 dias de entrega.";
            if (req.MinLeadDays is < 1 or > 14) return "A antecedência vai de 1 a 14 dias.";
            int? minutes = null;
            if (!string.IsNullOrWhiteSpace(req.OrderUntil))
            {
                if (!TimeOnly.TryParseExact(req.OrderUntil, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return "Horário limite inválido.";
                minutes = time.Hour * 60 + time.Minute;
            }
            var calendar = await db.DeliveryCalendars.FirstOrDefaultAsync(ct);
            if (calendar is null) db.DeliveryCalendars.Add(calendar = new DeliveryCalendar());
            if (calendar.Version != req.Version) return Stale;
            if (req.Weekdays is not null) calendar.Weekdays = string.Join(',', req.Weekdays.Distinct().Order());
            calendar.DaysAhead = req.DaysAhead ?? calendar.DaysAhead;
            calendar.MinLeadDays = req.MinLeadDays ?? calendar.MinLeadDays;
            calendar.OrderUntilMinutes = req.OrderUntil is null ? calendar.OrderUntilMinutes : minutes; // texto vazio tira o limite
            (calendar.Version, calendar.UpdatedBy, calendar.UpdatedAtUtc) = (calendar.Version + 1, db.Actor, DateTime.UtcNow);
            return null;
        }, ct)).RequirePermission(Permissions.DeliveryEdit);

        delivery.MapPut("/days", (ExceptionRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) => ApplyAsync(db, hub, req.Confirm, async () =>
        {
            if (!DateTime.TryParseExact(req.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return "Dia inválido.";
            if (day < OrderEndpoints.BrazilNow().Date) return "Esse dia já passou.";
            if (day > OrderEndpoints.BrazilNow().Date.AddYears(2)) return "Escolha um dia nos próximos dois anos.";
            if (req.Kind is not ("closed" or "open")) return "Diga se a Fruvi entrega ou não nesse dia.";
            var known = (await db.DeliverySlots.AsNoTracking().Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            var slots = req.Kind == "open" ? req.Slots ?? [] : [];
            if (slots.Any(s => !known.Contains(s.Id) || s.Capacity is < 0 or > 500)) return "Horário ou número de vagas inválido.";
            var until = "";
            if (req.Kind == "open" && !string.IsNullOrWhiteSpace(req.OrderUntil))
            {
                if (!DateTime.TryParseExact(req.OrderUntil, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return "Horário limite inválido.";
                if (at >= day.AddDays(1)) return "O limite para pedir precisa ser antes do fim do dia da entrega.";
                until = req.OrderUntil;
            }
            var row = await db.DeliveryExceptions.FirstOrDefaultAsync(e => e.Date == req.Date, ct);
            if ((row?.Version ?? 0) != (req.Version ?? 0)) return Stale;
            if (row is null) db.DeliveryExceptions.Add(row = new DeliveryException { Date = req.Date!, Version = 0 });
            (row.Kind, row.Name, row.OrderUntil) = (req.Kind, OrderEndpoints.Truncate(req.Name, 60) ?? "", until);
            row.Slots = string.Join(',', slots.DistinctBy(s => s.Id).Select(s => $"{s.Id}={s.Capacity}"));
            (row.Version, row.UpdatedBy, row.UpdatedAtUtc) = (row.Version + 1, db.Actor, DateTime.UtcNow);
            return null;
        }, ct)).RequirePermission(Permissions.DeliveryEdit);

        delivery.MapDelete("/days/{date}", (string date, bool? confirm, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) => ApplyAsync(db, hub, confirm == true, async () =>
        {
            if (await db.DeliveryExceptions.FirstOrDefaultAsync(e => e.Date == date, ct) is not { } row) return "Esse dia já segue a regra normal.";
            db.DeliveryExceptions.Remove(row);
            return null;
        }, ct)).RequirePermission(Permissions.DeliveryEdit);

        return app;
    }

    private const string Stale = "Outra pessoa mudou o calendário. Recarregue.";

    /// <summary>
    /// Aplica a mudança com a mesma trava da criação de pedido: nenhum pedido entra no meio.
    /// Se ela deixar algum pedido já combinado fora do calendário, não grava: devolve quais são e espera a pessoa confirmar.
    /// </summary>
    public static Task<IResult> ApplyAsync(FruviDbContext db, IHubContext<FruviHub> hub, bool confirm, Func<Task<string?>> change, CancellationToken ct) =>
        OrderTransaction.RunAsync<IResult>(db, OrderTransaction.Create, async () =>
        {
            var before = await DeliveryPlan.LoadAsync(db, ct);
            var booked = await DeliveryPlan.BookedAsync(db, OrderEndpoints.BrazilNow().Date, ct);
            await db.DeliveryCalendars.LoadAsync(ct);
            await db.DeliveryExceptions.LoadAsync(ct);
            await db.DeliverySlots.LoadAsync(ct);
            if (await change() is { } error)
            {
                db.ChangeTracker.Clear();
                return error == Stale ? Results.Conflict(new { error }) : Results.BadRequest(new { error });
            }
            var after = new DeliveryPlan(db.DeliveryCalendars.Local.FirstOrDefault() ?? new DeliveryCalendar(), db.DeliveryExceptions.Local.ToList(), db.DeliverySlots.Local.OrderBy(s => s.SortOrder).ToList());
            var known = before.Conflicts(booked).SelectMany(c => c.Orders.Select(o => o.Id)).ToHashSet();
            var affected = after.Conflicts(booked).Select(c => c with { Orders = c.Orders.Where(o => !known.Contains(o.Id)).ToList() }).Where(c => c.Orders.Count > 0).ToList();
            if (affected.Count > 0 && !confirm)
            {
                db.ChangeTracker.Clear();
                var n = affected.Sum(c => c.Orders.Count);
                return Results.Json(new { error = n == 1 ? "1 pedido já combinado fica fora desta mudança." : $"{n} pedidos já combinados ficam fora desta mudança.", needsConfirm = true, affected = affected.Select(View) }, statusCode: StatusCodes.Status409Conflict);
            }
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "delivery" }, ct);
            return Results.Ok(new { ok = true, kept = affected.Sum(c => c.Orders.Count) });
        }, ct);

    private static object? Special(DeliveryException? e) => e is null ? null
        : new { e.Kind, e.Name, slots = DeliveryPlan.Parse(e.Slots).Select(s => new { id = s.Key, capacity = s.Value }), e.OrderUntil, e.Version, e.UpdatedBy };

    private static object View(DeliveryPlan.Conflict c) => new { c.Date, c.SlotId, c.Slot, c.Reason, c.Capacity, orders = c.Orders.Select(o => new { o.Id, o.Customer }) };

    private static async Task<object> ViewAsync(FruviDbContext db, CancellationToken ct)
    {
        var plan = await DeliveryPlan.LoadAsync(db, ct);
        var now = OrderEndpoints.BrazilNow();
        var booked = await DeliveryPlan.BookedAsync(db, now.Date, ct);
        var count = booked.GroupBy(b => (b.Date, b.SlotId)).ToDictionary(g => g.Key, g => g.Count());
        var next = plan.NextDays(now).Select(DeliveryPlan.Key).ToHashSet();
        var c = plan.Calendar;
        return new
        {
            today = DeliveryPlan.Key(now),
            calendar = new { weekdays = DeliveryPlan.Days(c.Weekdays).Order(), c.DaysAhead, c.MinLeadDays, orderUntil = c.OrderUntilMinutes is { } m ? $"{m / 60:00}:{m % 60:00}" : "", c.Version, c.UpdatedBy, updatedAtUtc = c.UpdatedBy.Length > 0 ? c.UpdatedAtUtc : (DateTime?)null, text = plan.WeekText },
            slots = await db.DeliverySlots.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.StartHour).ToListAsync(ct),
            days = Enumerable.Range(0, 42).Select(i => now.Date.AddDays(i)).Select(d =>
            {
                var key = DeliveryPlan.Key(d);
                var e = plan.Exception(d);
                return new
                {
                    date = key, weekday = (int)d.DayOfWeek, open = plan.Opens(d), choosable = next.Contains(key), orders = booked.Count(b => b.Date == key),
                    slots = plan.SlotsOf(d).Select(s => new { s.Slot.Id, s.Slot.Label, s.Capacity, used = count.GetValueOrDefault((key, s.Slot.Id)) }),
                    special = Special(e)
                };
            }),
            // feriado sem decisão continua seguindo a regra da semana: a tela mostra e a equipe escolhe
            holidays = DeliveryPlan.Holidays(now.Year).Concat(DeliveryPlan.Holidays(now.Year + 1)).Where(h => h.Day >= now.Date && h.Day <= now.Date.AddDays(120))
                .Select(h => new { date = DeliveryPlan.Key(h.Day), h.Name, decided = plan.Exception(h.Day) is not null, open = plan.Opens(h.Day), orders = booked.Count(b => b.Date == DeliveryPlan.Key(h.Day)) }),
            later = (await db.DeliveryExceptions.AsNoTracking().ToListAsync(ct)).Where(e => string.CompareOrdinal(e.Date, DeliveryPlan.Key(now.Date.AddDays(42))) >= 0).OrderBy(e => e.Date)
                .Select(e => new { e.Date, special = Special(e), orders = booked.Count(b => b.Date == e.Date), slots = plan.SlotsOf(DateTime.ParseExact(e.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture)).Select(s => new { s.Slot.Id, s.Slot.Label, s.Capacity, used = count.GetValueOrDefault((e.Date, s.Slot.Id)) }) }),
            conflicts = plan.Conflicts(booked).Select(View)
        };
    }
}
