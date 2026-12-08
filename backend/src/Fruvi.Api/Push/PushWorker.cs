using Fruvi.Api.Emails;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Push;

/// <summary>
/// Mesma ideia dos e-mails: olha o que aconteceu e avisa no celular o que ainda não foi avisado.
/// Cada aviso ganha uma linha em PushLogs antes de sair, então nunca repete.
/// </summary>
public sealed class PushWorker(IServiceScopeFactory scopes, IPushSender push, IConfiguration config, ILogger<PushWorker> log) : BackgroundService
{
    public const string Welcome = "welcome", Confirmed = "confirmed", OnTheWay = "route", Delivered = "delivered", Team = "team", Promo = "promo";

    /// <summary>Mensagens descontraídas. Sem promessa de preço, estoque ou prazo.</summary>
    public static readonly (DayOfWeek? Day, string Title, string Body)[] Promos =
    [
        (null, "Sua fruteira tá te julgando 👀", "Só sobrou aquela banana solitária. Bora repor?"),
        (null, "Que tal uma melancia geladinha? 🍉", "Escolha o dia e a gente leva até você."),
        (null, "Seu eu do futuro agradece 🍎", "Fruta lavada na geladeira ganha de qualquer beliscada."),
        (null, "A salada não vai se montar sozinha 🥗", "Mas a gente leva os ingredientes até a sua porta."),
        (null, "Psiu… a feira abriu 🥭", "No sofá mesmo. Escolha o que quiser."),
        (DayOfWeek.Monday, "Segunda pede recomeço 🍌", "Comece a semana com a fruteira cheia."),
        (DayOfWeek.Friday, "Sextou com caipirinha? 🍋", "Limão, morango e abacaxi esperando por você."),
    ];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var every = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Push:PollSeconds", 20), 1, 600));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, stop);
                await SendPendingAsync(DateTime.UtcNow, stop);
                await SendPromosAsync(DateTime.UtcNow, stop);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogError(ex, "Falha ao preparar as notificações."); }
        }
    }

    public async Task<int> SendPendingAsync(DateTime now, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var day = now.AddHours(-24);
        var half = now.AddHours(-12);

        var confirmed = await db.Orders.AsNoTracking()
            .Where(o => o.Stage != OrderStage.Recusado
                && ((o.PaymentStatus == "paid" && o.PaidAtUtc > day) || (o.PaymentStatus == "none" && o.CreatedAtUtc > day)))
            .ToListAsync(ct);
        var route = await db.Orders.AsNoTracking().Where(o => o.Stage == OrderStage.EmRota && o.OutForDeliveryAtUtc > half).ToListAsync(ct);
        var delivered = await db.Orders.AsNoTracking().Where(o => o.Stage == OrderStage.Entregue && o.DeliveredAtUtc > day).ToListAsync(ct);
        var newcomers = await db.PushDevices.AsNoTracking().Where(d => !d.Team && d.CreatedAtUtc > day).Select(d => d.UserId).Distinct().ToListAsync(ct);

        var wanted = confirmed.Select(o => (Kind: Confirmed, Ref: o.Id, Order: (Order?)o))
            .Concat(confirmed.Select(o => (Kind: Team, Ref: o.Id, Order: (Order?)o)))
            .Concat(route.Select(o => (Kind: OnTheWay, Ref: o.Id, Order: (Order?)o)))
            .Concat(delivered.Select(o => (Kind: Delivered, Ref: o.Id, Order: (Order?)o)))
            .Concat(newcomers.Select(id => (Kind: Welcome, Ref: id, Order: (Order?)null)))
            .ToList();
        var ids = wanted.Select(w => $"{w.Kind}:{w.Ref}").ToList();
        var known = (await db.PushLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();

        var sent = 0;
        foreach (var (kind, reference, order) in wanted.Where(w => !known.Contains($"{w.Kind}:{w.Ref}")))
        {
            var userId = order?.UserId ?? reference;
            db.PushLogs.Add(new PushLog { Id = $"{kind}:{reference}", Kind = kind, UserId = userId, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);

            var devices = kind == Team
                // quem deixou de ser da equipe para de receber os pedidos dos clientes
                ? await db.PushDevices.Where(d => d.Team && db.UserProfiles.Any(u => u.Id == d.UserId && u.Role == "admin")).ToListAsync(ct)
                : await db.PushDevices.Where(d => !d.Team && d.UserId == userId).ToListAsync(ct);
            if (devices.Count == 0) continue;
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (kind is OnTheWay or Delivered && user is { NotifyDelivery: false }) continue;

            sent += await DeliverAsync(db, devices, Build(kind, order, user?.Name), ct);
        }
        return sent;
    }

    public static PushMessage Build(string kind, Order? order, string? name)
    {
        var first = EmailTemplates.FirstName(name);
        var url = order is null ? "/" : $"/#pedido={order.Id}";
        return kind switch
        {
            Welcome => new(first.Length > 0 ? $"Oi, {first}! 👋" : "Oi! 👋", "Sua feira agora vai até você.", "/", "welcome"),
            Confirmed => new("Pedido confirmado ✅", order!.DeliveryWindow, url, order.Id),
            OnTheWay => new("Saiu para entrega 🛵", "Suas frutas estão a caminho. Toque para acompanhar.", url, order!.Id),
            Delivered => new("Chegou! 🍓", "Como vieram as frutas? Toque para avaliar.", url, order!.Id),
            Team => new($"Novo pedido: {EmailTemplates.Money(order!.Total)} 🛒",
                $"{order.CustomerName} · {order.DeliveryWindow} · {Paid(order)}\n{order.Address}", "/equipe/", "team-" + order.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static string Paid(Order o) => o.PaymentStatus != "paid" ? "paga na entrega" : o.PaymentMethod == "pix" ? "pago no Pix" : "pago no cartão";

    /// <summary>
    /// No meio do dia (11h e 17h de Brasília), só para quem aceitou, sem pedido aberto nem recente:
    /// no máximo 3 por semana e com pelo menos 2 dias entre uma e outra.
    /// </summary>
    public async Task<int> SendPromosAsync(DateTime now, CancellationToken ct)
    {
        var local = now.AddHours(-3); // Brasília não tem horário de verão desde 2019
        if (!config.GetValue("Push:Promos", true) || local.Hour is not (11 or 17) || local.DayOfWeek == DayOfWeek.Sunday) return 0;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var users = await db.PushDevices.AsNoTracking()
            .Where(d => !d.Team && d.Promos && d.CreatedAtUtc < now.AddHours(-24)).Select(d => d.UserId).Distinct().ToListAsync(ct);

        var sent = 0;
        foreach (var userId in users)
        {
            var history = await db.PushLogs.AsNoTracking().Where(l => l.UserId == userId && l.Kind == Promo).Select(l => l.CreatedAtUtc).ToListAsync(ct);
            if (history.Any(at => at > now.AddHours(-44)) || history.Count(at => at > now.AddDays(-7)) >= 3) continue;
            var busy = await db.Orders.AsNoTracking().AnyAsync(o => o.UserId == userId && o.Stage != OrderStage.Recusado
                && (o.CreatedAtUtc > now.AddDays(-2) || (o.Stage != OrderStage.Entregue && o.CreatedAtUtc > now.AddDays(-8))), ct);
            if (busy) continue;

            var options = Promos.Where(p => p.Day is null || p.Day == local.DayOfWeek).ToList();
            // a mensagem do dia (segunda, sexta) entra primeiro; nos outros dias roda a lista
            var pick = options.FirstOrDefault(p => p.Day is not null);
            if (pick.Title is null) pick = options[history.Count % options.Count];

            db.PushLogs.Add(new PushLog { Id = $"{Promo}:{userId}:{local:yyyyMMdd}", Kind = Promo, UserId = userId, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await db.PushDevices.Where(d => !d.Team && d.Promos && d.UserId == userId).ToListAsync(ct);
            sent += await DeliverAsync(db, devices, new(pick.Title, pick.Body, "/", Promo), ct);
        }
        return sent;
    }

    private async Task<int> DeliverAsync(FruviDbContext db, List<PushDevice> devices, PushMessage message, CancellationToken ct)
    {
        var sent = 0;
        foreach (var device in devices)
        {
            var result = await push.SendAsync(device, message, ct);
            if (result == PushResult.Sent) sent++;
            else if (result == PushResult.Gone) db.PushDevices.Remove(device);
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}
