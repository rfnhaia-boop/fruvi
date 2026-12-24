using System.Globalization;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Orders;

/// <summary>Calendário de entrega já resolvido: a regra da semana mais as exceções de cada dia. A agenda da loja e a criação do pedido leem daqui.</summary>
public sealed class DeliveryPlan(DeliveryCalendar calendar, IReadOnlyCollection<DeliveryException> exceptions, IReadOnlyCollection<DeliverySlot> slots)
{
    public DeliveryCalendar Calendar { get; } = calendar;
    private readonly Dictionary<string, DeliveryException> _exceptions = exceptions.ToDictionary(e => e.Date);
    private readonly HashSet<int> _weekdays = Days(calendar.Weekdays);

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static HashSet<int> Days(string csv) => csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => int.TryParse(d, out var n) ? n : -1).Where(n => n is >= 0 and <= 6).ToHashSet();

    public static async Task<DeliveryPlan> LoadAsync(FruviDbContext db, CancellationToken ct) => new(
        await db.DeliveryCalendars.AsNoTracking().FirstOrDefaultAsync(ct) ?? new DeliveryCalendar(),
        await db.DeliveryExceptions.AsNoTracking().ToListAsync(ct),
        await db.DeliverySlots.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.StartHour).ToListAsync(ct));

    public DeliveryException? Exception(DateTime day) => _exceptions.GetValueOrDefault(Key(day));

    public bool Opens(DateTime day) => Exception(day) is { } e ? e.Kind == "open" : _weekdays.Contains((int)day.DayOfWeek);

    /// <summary>Horários do dia com as vagas de cada um. Num dia especial, valem só os listados, inclusive um horário que fica desligado nos dias comuns.</summary>
    public IReadOnlyList<(DeliverySlot Slot, int Capacity)> SlotsOf(DateTime day)
    {
        if (!Opens(day)) return [];
        var special = Parse(Exception(day)?.Slots);
        return special.Count == 0
            ? slots.Where(s => s.Active).Select(s => (s, s.Capacity)).ToList()
            : slots.Where(s => special.ContainsKey(s.Id)).Select(s => (s, special[s.Id])).ToList();
    }

    public static Dictionary<string, int> Parse(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split('='))
            .Where(x => x.Length == 2 && int.TryParse(x[1], out _)).GroupBy(x => x[0]).ToDictionary(g => g.Key, g => int.Parse(g.Last()[1], CultureInfo.InvariantCulture));

    /// <summary>Último momento para pedir para este dia, fora o corte de cada horário.</summary>
    public DateTime? OrderUntil(DateTime day) =>
        Exception(day) is { OrderUntil.Length: > 0 } e && DateTime.TryParseExact(e.OrderUntil, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at
        : Calendar.OrderUntilMinutes is { } minutes ? day.Date.AddDays(-Calendar.MinLeadDays).AddMinutes(minutes) : null;

    /// <summary>Já não dá para pedir neste horário? (now em horário de Brasília)</summary>
    public bool IsClosed(DeliverySlot slot, DateTime day, DateTime now) =>
        day.Date.AddHours(slot.StartHour).AddMinutes(-slot.CutoffMinutes) <= now || OrderUntil(day) is { } until && until <= now;

    /// <summary>Dias que o cliente pode escolher agora. Nunca inclui hoje.</summary>
    public List<DateTime> NextDays(DateTime now)
    {
        var list = new List<DateTime>();
        for (var i = Math.Max(1, Calendar.MinLeadDays); i <= 90 && list.Count < Calendar.DaysAhead; i++)
        {
            var day = now.Date.AddDays(i);
            if (SlotsOf(day).Count > 0 && !(OrderUntil(day) is { } until && until <= now)) list.Add(day);
        }
        return list;
    }

    private static readonly string[] Names = ["domingo", "segunda", "terça", "quarta", "quinta", "sexta", "sábado"];
    /// <summary>"de segunda a sábado", "todos os dias" ou "segunda, quarta e sexta".</summary>
    public string WeekText
    {
        get
        {
            var days = new[] { 1, 2, 3, 4, 5, 6, 0 }.Where(_weekdays.Contains).ToList();
            if (days.Count == 7) return "todos os dias";
            if (days.Count == 0) return "em dias combinados";
            var order = days.Select(d => d == 0 ? 7 : d).ToList();
            if (days.Count > 2 && order[^1] - order[0] == days.Count - 1) return $"de {Names[days[0]]} a {Names[days[^1]]}";
            return days.Count == 1 ? "de " + Names[days[0]] : string.Join(", ", days.SkipLast(1).Select(d => Names[d])) + " e " + Names[days[^1]];
        }
    }

    public sealed record Booked(string Id, string Customer, string Date, string SlotId);
    /// <param name="Reason">closed_day, closed_slot ou over_capacity.</param>
    public sealed record Conflict(string Date, string SlotId, string Slot, string Reason, int Capacity, IReadOnlyList<Booked> Orders);

    /// <summary>Pedidos confirmados que ainda vão sair.</summary>
    public static async Task<List<Booked>> BookedAsync(FruviDbContext db, DateTime today, CancellationToken ct)
    {
        var from = Key(today);
        return await db.Orders.AsNoTracking().Where(o => string.Compare(o.DeliveryDate, from) >= 0 && o.ReleasedAtUtc == null && o.Stage != OrderStage.Entregue && o.Stage != OrderStage.Recusado)
            .OrderBy(o => o.CreatedAtUtc).Select(o => new Booked(o.Id, o.CustomerName, o.DeliveryDate, o.DeliverySlotId)).ToListAsync(ct);
    }

    /// <summary>Pedidos já combinados que não cabem no calendário. O pedido nunca é mexido: isto só avisa.</summary>
    public List<Conflict> Conflicts(IEnumerable<Booked> booked) =>
        booked.GroupBy(b => (b.Date, b.SlotId)).Select(g =>
        {
            if (!DateTime.TryParseExact(g.Key.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
            var label = slots.FirstOrDefault(s => s.Id == g.Key.SlotId)?.Label ?? g.Key.SlotId;
            if (!Opens(day)) return new Conflict(g.Key.Date, g.Key.SlotId, label, "closed_day", 0, g.ToList());
            var slot = SlotsOf(day).Where(s => s.Slot.Id == g.Key.SlotId).Select(s => (int?)s.Capacity).FirstOrDefault();
            if (slot is null) return new Conflict(g.Key.Date, g.Key.SlotId, label, "closed_slot", 0, g.ToList());
            return g.Count() > slot ? new Conflict(g.Key.Date, g.Key.SlotId, label, "over_capacity", slot.Value, g.Skip(slot.Value).ToList()) : null;
        }).OfType<Conflict>().OrderBy(c => c.Date).ThenBy(c => slots.FirstOrDefault(s => s.Id == c.SlotId)?.StartHour ?? 24).ToList();

    /// <summary>Feriados nacionais. São sugestão para a equipe decidir: nenhum fecha a loja sozinho.</summary>
    public static IEnumerable<(DateTime Day, string Name)> Holidays(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100, h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30, l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7, m = (a + 11 * h + 22 * l) / 451;
        var easter = new DateTime(year, (h + l - 7 * m + 114) / 31, (h + l - 7 * m + 114) % 31 + 1);
        return new (DateTime, string)[]
        {
            (new(year, 1, 1), "Ano-Novo"), (easter.AddDays(-2), "Sexta-feira Santa"), (new(year, 4, 21), "Tiradentes"), (new(year, 5, 1), "Dia do Trabalho"),
            (new(year, 9, 7), "Independência"), (new(year, 10, 12), "Nossa Senhora Aparecida"), (new(year, 11, 2), "Finados"), (new(year, 11, 15), "Proclamação da República"),
            (new(year, 11, 20), "Consciência Negra"), (new(year, 12, 25), "Natal")
        }.OrderBy(x => x.Item1);
    }
}
