using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using System.Globalization;
using System.Text.RegularExpressions;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class DeliveryEndpoints
{
    /// <summary>Quantos dias de entrega (segunda a sábado) à frente o cliente pode escolher (o 1º é o padrão).</summary>
    public const int BusinessDaysAhead = 5;

    public sealed record ZoneRequest(string? Id, string? Name, decimal? DistanceKm, string? Tier, bool? Active, int? SortOrder);
    public sealed record SlotRequest(string? Id, string? Label, string? Name, int? StartHour, int? Capacity, int? CutoffMinutes, bool? Active, int? SortOrder);

    private static readonly Regex IdRegex = new("^[a-z0-9-]{1,40}$", RegexOptions.Compiled);

    public static IEndpointRouteBuilder MapDeliveryEndpoints(this IEndpointRouteBuilder app)
    {
        var pub = app.MapGroup("/api/delivery").WithTags("Delivery");
        var admin = app.MapGroup("/api/delivery").WithTags("Delivery").RequireAuthorization("AdminOnly");

        pub.MapGet("/zones", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var q = db.DeliveryZones.AsNoTracking().AsQueryable();
            if (!ctx.IsFruviAdmin()) q = q.Where(z => z.Active);
            return Results.Ok(await q.OrderBy(z => z.SortOrder).ThenBy(z => z.Name).ToListAsync(ct));
        });

        pub.MapGet("/slots", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var slots = await db.DeliverySlots.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.StartHour).ToListAsync(ct);
            return Results.Ok(ctx.IsFruviAdmin() ? slots : slots.Where(s => s.Active).Select(s => new { s.Id, s.Label, s.Name, s.StartHour, s.Active, s.SortOrder }));
        });

        // Vagas por dia e janela, já descontando janela encerrada. O app usa para desabilitar o que está cheio.
        pub.MapGet("/availability", async (FruviDbContext db, CancellationToken ct) =>
        {
            var now = OrderEndpoints.BrazilNow();
            var plan = await DeliveryPlan.LoadAsync(db, ct);
            var dates = plan.NextDays(now);
            var keys = dates.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
            var counts = await db.Orders.AsNoTracking()
                .Where(o => keys.Contains(o.DeliveryDate) && o.ReleasedAtUtc == null) // cancelado devolve a vaga, igual na criação do pedido
                .GroupBy(o => new { o.DeliveryDate, o.DeliverySlotId })
                .Select(g => new { g.Key.DeliveryDate, g.Key.DeliverySlotId, N = g.Count() })
                .ToListAsync(ct);
            var used = counts.ToDictionary(c => (c.DeliveryDate, c.DeliverySlotId), c => c.N);

            var days = dates.Select((d, i) => new
            {
                date = keys[i],
                offset = i,
                weekday = (int)d.DayOfWeek,
                isDefault = i == 0,
                slots = plan.SlotsOf(d).Select(x =>
                {
                    var s = x.Slot;
                    used.TryGetValue((keys[i], s.Id), out var n);
                    var closed = plan.IsClosed(s, d, now);
                    var available = Math.Max(0, x.Capacity - n);
                    return new
                    {
                        s.Id,
                        s.Label,
                        s.Name,
                        available = available is > 0 and <= 3 ? available : (int?)null, // só o aviso de últimas vagas; o movimento da loja não é público
                        open = !closed && available > 0,
                        reason = closed ? "encerrado" : (available == 0 ? "lotado" : null)
                    };
                })
            });
            return Results.Ok(new { now = now.ToString("s", CultureInfo.InvariantCulture), week = plan.WeekText, days });
        });

        // Está dentro do raio de entrega? (usa as coordenadas do hub configuradas no Desk)
        pub.MapGet("/coverage", async (double lat, double lng, FruviDbContext db, CancellationToken ct) =>
        {
            var cfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
            var km = DeliveryRules.DistanceKm(cfg.HubLat, cfg.HubLng, lat, lng);
            return Results.Ok(new { covered = km <= cfg.GeoRadiusKm, distanceKm = Math.Round(km, 1), radiusKm = cfg.GeoRadiusKm });
        });

        // ---- Administração (Desk) ----
        admin.MapPost("/zones", async (ZoneRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var name = OrderEndpoints.Truncate(req.Name, 120);
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "Informe o nome do condomínio ou bairro." });
            var id = (req.Id ?? string.Empty).Trim().ToLowerInvariant();
            DeliveryZone? zone = null;
            if (id.Length > 0)
            {
                if (!IdRegex.IsMatch(id)) return Results.BadRequest(new { error = "Id inválido." });
                zone = await db.DeliveryZones.FirstOrDefaultAsync(z => z.Id == id, ct);
            }
            if (zone is null)
            {
                id = id.Length > 0 ? id : $"z-{Guid.NewGuid():N}"[..10];
                zone = new DeliveryZone { Id = id, SortOrder = (await db.DeliveryZones.MaxAsync(z => (int?)z.SortOrder, ct) ?? 0) + 1 };
                db.DeliveryZones.Add(zone);
            }
            zone.Name = name;
            if (req.DistanceKm.HasValue) zone.DistanceKm = Math.Clamp(req.DistanceKm.Value, 0m, 100m);
            if (!string.IsNullOrWhiteSpace(req.Tier)) zone.Tier = OrderEndpoints.Truncate(req.Tier, 40)!;
            if (req.Active.HasValue) zone.Active = req.Active.Value;
            if (req.SortOrder.HasValue) zone.SortOrder = req.SortOrder.Value;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "delivery" }, ct);
            return Results.Ok(zone);
        }).RequirePermission(Permissions.DeliveryEdit);

        admin.MapPatch("/zones/{id}/toggle", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var zone = await db.DeliveryZones.FirstOrDefaultAsync(z => z.Id == id, ct);
            if (zone is null) return Results.NotFound();
            zone.Active = !zone.Active;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "delivery" }, ct);
            return Results.Ok(zone);
        }).RequirePermission(Permissions.DeliveryEdit);

        admin.MapDelete("/zones/{id}", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var zone = await db.DeliveryZones.FirstOrDefaultAsync(z => z.Id == id, ct);
            if (zone is null) return Results.NotFound();
            db.DeliveryZones.Remove(zone);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "delivery" }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.DeliveryEdit);

        admin.MapPost("/slots", (SlotRequest req, bool? confirm, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var id = (req.Id ?? string.Empty).Trim().ToLowerInvariant();
            return SlotAsync(db, hub, id, confirm == true, async () =>
            {
                if (!IdRegex.IsMatch(id)) return "Id do horário inválido (use letras minúsculas, números e hífen).";
                var label = OrderEndpoints.Truncate(req.Label, 30);
                if (string.IsNullOrWhiteSpace(label)) return "Informe o horário, ex.: 07h–09h.";
                if (req.StartHour is < 0 or > 23) return "Hora de início deve ficar entre 0 e 23.";
                var slot = await db.DeliverySlots.FirstOrDefaultAsync(s => s.Id == id, ct);
                if (slot is null)
                {
                    slot = new DeliverySlot { Id = id, SortOrder = (await db.DeliverySlots.MaxAsync(s => (int?)s.SortOrder, ct) ?? 0) + 1 };
                    db.DeliverySlots.Add(slot);
                }
                slot.Label = label;
                slot.Name = OrderEndpoints.Truncate(req.Name, 40) ?? slot.Name;
                if (req.StartHour.HasValue) slot.StartHour = req.StartHour.Value;
                if (req.Capacity.HasValue) slot.Capacity = Math.Clamp(req.Capacity.Value, 0, 500);
                if (req.CutoffMinutes.HasValue) slot.CutoffMinutes = Math.Clamp(req.CutoffMinutes.Value, 0, 24 * 60);
                if (req.Active.HasValue) slot.Active = req.Active.Value;
                if (req.SortOrder.HasValue) slot.SortOrder = req.SortOrder.Value;
                return null;
            }, ct);
        }).RequirePermission(Permissions.DeliveryEdit);

        admin.MapPatch("/slots/{id}/toggle", async (string id, bool? confirm, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (!await db.DeliverySlots.AnyAsync(s => s.Id == id, ct)) return Results.NotFound();
            return await SlotAsync(db, hub, id, confirm == true, async () =>
            {
                var slot = await db.DeliverySlots.FirstAsync(s => s.Id == id, ct);
                slot.Active = !slot.Active;
                return null;
            }, ct);
        }).RequirePermission(Permissions.DeliveryEdit);

        // Só remove janela que nunca recebeu pedido; senão, desative.
        admin.MapDelete("/slots/{id}", async (string id, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var slot = await db.DeliverySlots.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (slot is null) return Results.NotFound();
            if (await db.Orders.AnyAsync(o => o.DeliverySlotId == id, ct))
                return Results.Conflict(new { error = "Esse horário já tem pedidos. Desative em vez de apagar." });
            db.DeliverySlots.Remove(slot);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "delivery" }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.DeliveryEdit);

        return app;
    }

    /// <summary>Muda um horário; se algum pedido combinado ficar de fora, avisa antes de gravar. Devolve o horário como ficou.</summary>
    private static async Task<IResult> SlotAsync(FruviDbContext db, IHubContext<FruviHub> hub, string id, bool confirm, Func<Task<string?>> change, CancellationToken ct)
    {
        var result = await StoreSetupEndpoints.ApplyAsync(db, hub, confirm, change, ct);
        return result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK } ? Results.Ok(await db.DeliverySlots.AsNoTracking().FirstAsync(s => s.Id == id, ct)) : result;
    }
}

/// <summary>Regras de entrega compartilhadas entre a agenda pública e a criação de pedido.</summary>
public static class DeliveryRules
{
    public sealed record SlotCheck(bool Ok, string? Error, DeliverySlot? Slot, string? Date);

    public static bool IsBusinessDay(DateTime d) => d.DayOfWeek is not DayOfWeek.Sunday;

    /// <summary>Próximos <paramref name="count"/> dias de entrega depois de <paramref name="today"/> (nunca inclui hoje).</summary>
    public static List<DateTime> BusinessDays(DateTime today, int count)
    {
        var list = new List<DateTime>();
        var d = today.Date;
        while (list.Count < count)
        {
            d = d.AddDays(1);
            if (IsBusinessDay(d)) list.Add(d);
        }
        return list;
    }

    /// <summary>Data real × prometida. Negativo = antecipada, positivo = atrasada.</summary>
    public static (string Timing, int Diff) Timing(string promisedDate, DateTime deliveredBrazil)
    {
        if (!DateTime.TryParseExact(promisedDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var promised))
            return (string.Empty, 0);
        var diff = (deliveredBrazil.Date - promised.Date).Days;
        return (diff < 0 ? "early" : diff > 0 ? "late" : "on_time", diff);
    }

    /// <summary>A janela já passou do horário de corte? (now em horário de Brasília)</summary>
    public static bool IsClosed(DeliverySlot slot, DateTime day, DateTime now)
        => day.Date.AddHours(slot.StartHour).AddMinutes(-slot.CutoffMinutes) <= now;

    public static async Task<SlotCheck> CheckSlotAsync(FruviDbContext db, string? slotKey, string? dateText, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(slotKey) || string.IsNullOrWhiteSpace(dateText))
            return new(false, "Escolha o dia e o horário da entrega.", null, null);

        if (!DateTime.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return new(false, "Dia de entrega inválido.", null, null);

        var now = OrderEndpoints.BrazilNow();
        var plan = await DeliveryPlan.LoadAsync(db, ct);
        if (day.Date <= now.Date)
            return new(false, "Não entregamos no mesmo dia. Escolha a partir do próximo dia de entrega.", null, null);
        if (!plan.Opens(day))
            return new(false, plan.Exception(day) is { Name.Length: > 0 } closed ? $"Não entregamos em {day:dd/MM} ({closed.Name}). Escolha outro dia." : $"Entregamos {plan.WeekText}. Escolha outro dia.", null, null);
        if (!plan.NextDays(now).Contains(day.Date))
            return new(false, plan.OrderUntil(day) is { } until && until <= now ? "O prazo para pedir para esse dia já acabou. Escolha outro." : "Esse dia ainda não está disponível para agendar.", null, null);

        var key = slotKey.Trim();
        var (slot, capacity) = plan.SlotsOf(day).FirstOrDefault(s => s.Slot.Id == key || s.Slot.Label == key);
        if (slot is null) return new(false, "Esse horário não está disponível nesse dia. Escolha outro.", null, null);

        if (plan.IsClosed(slot, day, now))
            return new(false, $"O horário {slot.Label} já encerrou para esse dia. Escolha outro.", slot, null);

        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var used = await db.Orders.CountAsync(o => o.DeliveryDate == date && o.DeliverySlotId == slot.Id && o.ReleasedAtUtc == null, ct);
        if (used >= capacity)
            return new(false, $"O horário {slot.Label} está lotado nesse dia. Escolha outro.", slot, null);

        return new(true, null, slot, date);
    }

    public static double DistanceKm(double lat1, double lng1, double lat2, double lng2)
    {
        const double R = 6371.0;
        static double Rad(double d) => d * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
              + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
