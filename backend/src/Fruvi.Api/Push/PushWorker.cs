using Fruvi.Api.Emails;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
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
    public const string Welcome = "welcome", Confirmed = "confirmed", OnTheWay = "route", Delivered = "delivered", Team = "team", Promo = "promo", Message = "msg", Access = "ask", Gift = "coupon", Supplier = "supplier",
        Unpaid = "unpaid", Refused = "refused", Eve = "eve", Reply = "reply", Swap = "swap";
    private DateTime nextGrant;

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
                await SendCouponsAsync(DateTime.UtcNow, stop);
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

        // o Pix ainda não caiu: um lembrete com 10 minutos de pedido, enquanto dá tempo de pagar
        var (waiting, soon) = (now.AddMinutes(-10), now.AddMinutes(3));
        var unpaid = await db.Orders.AsNoTracking().Where(o => o.PaymentStatus == "pending" && o.PaymentMethod == "pix" && o.Stage == OrderStage.Novo
            && o.CreatedAtUtc <= waiting && o.PaymentExpiresAtUtc > soon).ToListAsync(ct);
        // cancelado pela loja (o que venceu sem pagar não entra)
        var recent = now.AddHours(-2);
        var refused = await db.Orders.AsNoTracking().Where(o => o.Stage == OrderStage.Recusado && o.PaymentStatus != "expired" && o.RejectedAtUtc > recent).ToListAsync(ct);
        // véspera da entrega, das 18h às 20h, para quem não pediu agora há pouco
        var local = now.AddHours(-3);
        var (tomorrow, earlier) = (DeliveryPlan.Key(local.AddDays(1)), now.AddHours(-3));
        var eve = local.Hour is < 18 or >= 20 ? [] : await db.Orders.AsNoTracking().Where(o => o.DeliveryDate == tomorrow && o.CreatedAtUtc < earlier
            && o.ReleasedAtUtc == null && (o.PaymentStatus == "paid" || o.PaymentStatus == "none") && o.Stage != OrderStage.Recusado
            && o.Stage != OrderStage.EmRota && o.Stage != OrderStage.Entregue).ToListAsync(ct);

        var wanted = confirmed.Select(o => (Kind: Confirmed, Ref: o.Id, Order: (Order?)o))
            .Concat(confirmed.Select(o => (Kind: Team, Ref: o.Id, Order: (Order?)o)))
            .Concat(route.Select(o => (Kind: OnTheWay, Ref: o.Id, Order: (Order?)o)))
            .Concat(delivered.Select(o => (Kind: Delivered, Ref: o.Id, Order: (Order?)o)))
            .Concat(unpaid.Select(o => (Kind: Unpaid, Ref: o.Id, Order: (Order?)o)))
            .Concat(refused.Select(o => (Kind: Refused, Ref: o.Id, Order: (Order?)o)))
            .Concat(eve.Select(o => (Kind: Eve, Ref: o.Id, Order: (Order?)o)))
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
                // só quem está na equipe agora e pode ver pedidos
                ? await StaffAccess.TeamDevicesAsync(db, config, Permissions.OrdersView, ct)
                : await db.PushDevices.Where(d => !d.Team && d.UserId == userId).ToListAsync(ct);
            if (devices.Count == 0) continue;
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (kind is OnTheWay or Delivered or Eve && user is { NotifyDelivery: false }) continue;

            sent += await DeliverAsync(db, devices, Build(kind, order, user?.Name), ct);
        }
        return sent + await SendSuppliersAsync(db, now, ct) + await SendMessagesAsync(db, now, ct) + await SendRepliesAsync(db, now, ct) + await SendSwapsAsync(db, now, ct) + await SendAccessAsync(db, now, ct);
    }

    /// <summary>Pedido novo apita no celular do fornecedor. Vários de uma vez viram um aviso só, sem nome nem valor.</summary>
    private async Task<int> SendSuppliersAsync(FruviDbContext db, DateTime now, CancellationToken ct)
    {
        var day = now.AddHours(-24);
        var waiting = await (from s in db.SupplierOrders.AsNoTracking()
                             join o in db.Orders.AsNoTracking() on s.OrderId equals o.Id
                             where o.Stage == OrderStage.Novo && o.ReleasedAtUtc == null && o.ArchivedAtUtc == null
                                 && ((o.PaymentStatus == "paid" && o.PaidAtUtc > day) || (o.PaymentStatus == "none" && o.CreatedAtUtc > day))
                             select new { s.OrderId, s.SupplierId }).ToListAsync(ct);
        var ids = waiting.Select(w => $"{Supplier}:{w.OrderId}").ToList();
        var known = (await db.PushLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var group in waiting.Where(w => !known.Contains($"{Supplier}:{w.OrderId}")).GroupBy(w => w.SupplierId))
        {
            foreach (var w in group) db.PushLogs.Add(new PushLog { Id = $"{Supplier}:{w.OrderId}", Kind = Supplier, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await db.SupplierDevices.Where(d => db.SupplierUsers.Any(u => u.UserId == d.UserId && u.SupplierId == group.Key && u.Active)).ToListAsync(ct);
            var count = group.Count();
            var message = new PushMessage(count == 1 ? "Pedido novo" : $"{count} pedidos novos", "Toque para ver e aceitar.", "/fornecedor/", "fornecedor-novos");
            foreach (var d in devices)
            {
                var result = await push.SendAsync(new PushDevice { Id = d.Id, UserId = d.UserId, Endpoint = d.Endpoint, P256dh = d.P256dh, Auth = d.Auth }, message, ct);
                if (result == PushResult.Sent) sent++;
                else if (result == PushResult.Gone) db.SupplierDevices.Remove(d);
            }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }

    /// <summary>Mensagem de cliente apita para a equipe. A mesma conversa troca o aviso em vez de empilhar.</summary>
    private async Task<int> SendMessagesAsync(FruviDbContext db, DateTime now, CancellationToken ct)
    {
        var recent = now.AddHours(-1);
        var messages = await db.ChatMessages.AsNoTracking().Where(m => m.From == "client" && m.CreatedAtUtc > recent).OrderBy(m => m.Id).ToListAsync(ct);
        if (messages.Count == 0) return 0;
        var ids = messages.Select(m => $"{Message}:{m.Id}").ToList();
        var known = (await db.PushLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var conversation in messages.Where(m => !known.Contains($"{Message}:{m.Id}")).GroupBy(m => m.ConversationId))
        {
            var info = await db.Conversations.AsNoTracking().Where(c => c.Id == conversation.Key).Select(c => new { c.UserId }).FirstOrDefaultAsync(ct);
            foreach (var m in conversation)
                db.PushLogs.Add(new PushLog { Id = $"{Message}:{m.Id}", Kind = Message, UserId = info?.UserId ?? "", CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await StaffAccess.TeamDevicesAsync(db, config, Permissions.ChatReply, ct);
            var text = Redact.Text(conversation.Last().Text);
            // o aviso aparece na tela bloqueada: sem o nome do cliente
            sent += await DeliverAsync(db, devices, new("Mensagem de cliente 💬",
                text.Length > 140 ? text[..140] + "…" : text, "/equipe/#mensagens", "msg-" + conversation.Key), ct);
        }
        return sent;
    }

    /// <summary>A equipe respondeu na conversa: avisa o cliente. Várias respostas seguidas viram um aviso só, com a última.</summary>
    private async Task<int> SendRepliesAsync(FruviDbContext db, DateTime now, CancellationToken ct)
    {
        var recent = now.AddHours(-1);
        var replies = await db.ChatMessages.AsNoTracking().Where(m => m.From == "agent" && m.CreatedAtUtc > recent).OrderBy(m => m.Id).ToListAsync(ct);
        if (replies.Count == 0) return 0;
        var ids = replies.Select(m => $"{Reply}:{m.Id}").ToList();
        var known = (await db.PushLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var conversation in replies.Where(m => !known.Contains($"{Reply}:{m.Id}")).GroupBy(m => m.ConversationId))
        {
            var userId = await db.Conversations.AsNoTracking().Where(c => c.Id == conversation.Key).Select(c => c.UserId).FirstOrDefaultAsync(ct) ?? "";
            foreach (var m in conversation) db.PushLogs.Add(new PushLog { Id = $"{Reply}:{m.Id}", Kind = Reply, UserId = userId, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            if (userId.Length == 0) continue;
            var text = Redact.Text(conversation.Last().Text);
            sent += await DeliverAsync(db, await CustomerDevicesAsync(db, userId, ct),
                new("A Fruvi respondeu 💬", text.Length > 140 ? text[..140] + "…" : text, "/#conversa", "reply"), ct);
        }
        return sent;
    }

    /// <summary>Faltou um item e a equipe sugeriu uma troca: ela só vale com o sim do cliente, então ele precisa saber.</summary>
    private async Task<int> SendSwapsAsync(FruviDbContext db, DateTime now, CancellationToken ct)
    {
        var day = now.AddHours(-24);
        var open = await (from c in db.OrderChanges.AsNoTracking()
                          join o in db.Orders.AsNoTracking() on c.OrderId equals o.Id
                          where c.Status == "proposed" && c.CreatedAtUtc > day && o.ReleasedAtUtc == null
                          orderby c.Id
                          select new { c.Id, c.FromName, c.Name, c.OrderId, o.UserId }).ToListAsync(ct);
        if (open.Count == 0) return 0;
        var ids = open.Select(c => $"{Swap}:{c.Id}").ToList();
        var known = (await db.PushLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var order in open.Where(c => !known.Contains($"{Swap}:{c.Id}")).GroupBy(c => (c.OrderId, c.UserId)))
        {
            foreach (var c in order) db.PushLogs.Add(new PushLog { Id = $"{Swap}:{c.Id}", Kind = Swap, UserId = order.Key.UserId, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var text = order.Count() == 1 ? $"{order.First().FromName} por {order.First().Name}? Toque para responder." : $"{order.Count()} itens esperando o seu sim. Toque para responder.";
            sent += await DeliverAsync(db, await CustomerDevicesAsync(db, order.Key.UserId, ct),
                new("Podemos trocar um item? 🔄", text, $"/#pedido={order.Key.OrderId}", "swap-" + order.Key.OrderId), ct);
        }
        return sent;
    }

    private static Task<List<PushDevice>> CustomerDevicesAsync(FruviDbContext db, string userId, CancellationToken ct) =>
        db.PushDevices.Where(d => !d.Team && d.UserId == userId).ToListAsync(ct);

    /// <summary>Alguém pediu acesso: apita só para quem aprova.</summary>
    private async Task<int> SendAccessAsync(FruviDbContext db, DateTime now, CancellationToken ct)
    {
        if (Fruvi.Api.Team.TeamAccess.OwnerEmail(config)?.ToLowerInvariant() is not { } owner) return 0;
        // o prazo do link diz quando foi pedido; só avisa pedido da última hora
        var asked = now + Fruvi.Api.Team.TeamAccess.LinkLife - TimeSpan.FromHours(1);
        var requests = await db.TeamRequests.AsNoTracking().Where(r => r.Status == "pending" && r.ExpiresAtUtc > asked).ToListAsync(ct);
        var sent = 0;
        foreach (var request in requests)
        {
            var id = $"{Access}:{request.Id}:{request.ExpiresAtUtc:yyyyMMdd}";
            if (await db.PushLogs.AnyAsync(l => l.Id == id, ct)) continue;
            db.PushLogs.Add(new PushLog { Id = id, Kind = Access, UserId = request.Id, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await db.PushDevices.Where(d => d.Team && db.UserProfiles.Any(u => u.Id == d.UserId && u.Role == "admin" && u.Email.ToLower() == owner)).ToListAsync(ct);
            sent += await DeliverAsync(db, devices, new("Pedido de acesso 🔐", "Alguém quer entrar na equipe. Toque para decidir.", "/equipe/#acessos", "ask-" + request.Id), ct);
        }
        return sent;
    }

    /// <summary>
    /// Cupom ganho avisa no celular, só de dia (8h às 20h) e para quem aceitou novidades. Uma vez por hora
    /// também entrega os cupons de quem anda sem abrir o app (é quando o de "saudade" nasce).
    /// </summary>
    public async Task<int> SendCouponsAsync(DateTime now, CancellationToken ct)
    {
        if (now.AddHours(-3).Hour is < 8 or >= 20) return 0;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var users = await db.PushDevices.AsNoTracking().Where(d => !d.Team && d.Promos).Select(d => d.UserId).Distinct().ToListAsync(ct);
        if (now >= nextGrant)
        {
            foreach (var userId in users) await Fruvi.Api.Payments.CouponRewards.GrantAsync(db, userId, now, ct);
            nextGrant = now.AddHours(1);
        }

        var since = now.AddDays(-1);
        var fresh = await db.Coupons.AsNoTracking()
            .Where(c => c.Active && c.UserId != null && users.Contains(c.UserId) && c.CreatedAtUtc > since).ToListAsync(ct);
        var sent = 0;
        foreach (var coupon in fresh)
        {
            var id = $"{Gift}:{coupon.Code}";
            if (await db.PushLogs.AnyAsync(l => l.Id == id, ct)) continue;
            db.PushLogs.Add(new PushLog { Id = id, Kind = Gift, UserId = coupon.UserId!, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await db.PushDevices.Where(d => !d.Team && d.Promos && d.UserId == coupon.UserId).ToListAsync(ct);
            var what = coupon.Type == "shipping" ? "frete grátis" : coupon.Label;
            sent += await DeliverAsync(db, devices, new($"Você ganhou {what} 🎁", $"{coupon.Description}. {coupon.Expires}.", "/", Gift), ct);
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
            Unpaid => new("Seu Pix ainda não caiu ⏳", $"Guardamos o pedido até {order!.PaymentExpiresAtUtc!.Value.AddHours(-3):HH:mm}. Toque para pagar.", url, order.Id),
            Refused => new("Seu pedido foi cancelado", order!.RejectReason is { Length: > 0 and <= 120 } why ? $"{why.TrimEnd('.')}. Toque para ver." : "Toque para ver o motivo.", url, order.Id),
            Eve => new("Amanhã tem entrega 🧺", order!.DeliveryWindow.Split('·') is { Length: > 1 } parts ? $"Suas frutas chegam no horário {parts[^1].Trim()}." : "Suas frutas chegam amanhã.", url, order.Id),
            Team => new($"Novo pedido: {EmailTemplates.Money(order!.Total)} 🛒",
                $"{order.DeliveryWindow} · {Paid(order)}", "/equipe/", "team-" + order.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static string Paid(Order o) => o.PaymentStatus != "paid" ? "paga na entrega" : o.PaymentMethod == "pix" ? "pago no Pix" : "pago no cartão";

    /// <summary>
    /// No meio do dia (11h e 17h de Brasília), só para quem aceitou, sem pedido aberto nem recente:
    /// no máximo 3 por semana e com pelo menos 2 dias entre uma e outra. Quando uma data chega (Ano Novo, Natal…),
    /// ela toma o lugar das mensagens comuns, inclusive guardando a vaga da semana. Fora disso vem primeiro o cupom
    /// que está vencendo, depois o lembrete de uma semana da última entrega e só então a mensagem do dia.
    /// </summary>
    public async Task<int> SendPromosAsync(DateTime now, CancellationToken ct)
    {
        var local = now.AddHours(-3); // Brasília não tem horário de verão desde 2019
        if (!config.GetValue("Push:Promos", true) || local.Hour is not (11 or 17) || local.DayOfWeek == DayOfWeek.Sunday) return 0;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var users = await db.PushDevices.AsNoTracking()
            .Where(d => !d.Team && d.Promos && d.CreatedAtUtc < now.AddHours(-24)).Select(d => d.UserId).Distinct().ToListAsync(ct);

        var plan = await DeliveryPlan.LoadAsync(db, ct);
        var season = await SeasonTodayAsync(db, plan, local, ct);
        var ahead = Seasons.Between(plan, local.AddDays(1), local.AddDays(6)).Count;
        var close = Seasons.Between(plan, local, local.AddDays(2)).Count > 0;
        if (season is null && close) return 0; // data chegando: nada de mensagem comum colada nela

        var sent = 0;
        foreach (var userId in users)
        {
            var history = await db.PushLogs.AsNoTracking().Where(l => l.UserId == userId && l.Kind == Promo).Select(l => l.CreatedAtUtc).ToListAsync(ct);
            var week = history.Count(at => at > now.AddDays(-7));
            if (season is not null ? week >= 3 || history.Any(at => at.AddHours(-3).Date == local.Date)
                : week >= 3 - ahead || history.Any(at => at > now.AddHours(-44))) continue;
            var busy = await db.Orders.AsNoTracking().AnyAsync(o => o.UserId == userId && o.Stage != OrderStage.Recusado
                && (o.CreatedAtUtc > now.AddDays(-2) || (o.Stage != OrderStage.Entregue && o.CreatedAtUtc > now.AddDays(-8))), ct);
            if (busy) continue;

            var message = season is not null ? new PushMessage(season.Title, season.Body, "/", Promo)
                : await ReminderAsync(db, userId, now, ct) ?? Usual(local, history.Count);

            db.PushLogs.Add(new PushLog { Id = $"{Promo}:{userId}:{local:yyyyMMdd}", Kind = Promo, UserId = userId, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
            var devices = await db.PushDevices.Where(d => !d.Team && d.Promos && d.UserId == userId).ToListAsync(ct);
            sent += await DeliverAsync(db, devices, message, ct);
        }
        return sent;
    }

    private static PushMessage Usual(DateTime local, int count)
    {
        var options = Promos.Where(p => p.Day is null || p.Day == local.DayOfWeek).ToList();
        // a mensagem do dia (segunda, sexta) entra primeiro; nos outros dias roda a lista
        var pick = options.FirstOrDefault(p => p.Day is not null);
        if (pick.Title is null) pick = options[count % options.Count];
        return new(pick.Title, pick.Body, "/", Promo);
    }

    /// <summary>O aviso de data de hoje, só enquanto o último dia ainda aceita pedido e tem vaga.</summary>
    private static async Task<Seasons.Wave?> SeasonTodayAsync(FruviDbContext db, DeliveryPlan plan, DateTime local, CancellationToken ct)
    {
        if (Seasons.Between(plan, local, local).FirstOrDefault() is not { } wave || !plan.NextDays(local).Contains(wave.Deadline)) return null;
        var date = DeliveryPlan.Key(wave.Deadline);
        var used = await db.Orders.AsNoTracking().Where(o => o.DeliveryDate == date && o.ReleasedAtUtc == null).Select(o => o.DeliverySlotId).ToListAsync(ct);
        return plan.SlotsOf(wave.Deadline).Any(s => !plan.IsClosed(s.Slot, wave.Deadline, local) && used.Count(id => id == s.Slot.Id) < s.Capacity) ? wave : null;
    }

    /// <summary>Lembrete que é só desta pessoa: cupom dela no fim do prazo ou uma semana da última entrega.</summary>
    private static async Task<PushMessage?> ReminderAsync(FruviDbContext db, string userId, DateTime now, CancellationToken ct)
    {
        var coupon = (await CouponRewards.AvailableAsync(db, userId, now, ct))
            .Where(c => c.UserId == userId && c.Active && c.ExpiresAtUtc > now.AddHours(12) && c.ExpiresAtUtc <= now.AddHours(48)).MinBy(c => c.ExpiresAtUtc);
        if (coupon is not null) return new("Seu cupom está acabando ⏰", $"{coupon.Label} · {coupon.Conditions}. {coupon.Expires}.", "/", Promo);

        var last = await db.Orders.AsNoTracking().Where(o => o.UserId == userId && o.Stage == OrderStage.Entregue && o.DeliveredAtUtc != null)
            .OrderByDescending(o => o.DeliveredAtUtc).Select(o => new { o.Id, o.DeliveredAtUtc }).FirstOrDefaultAsync(ct);
        // a faixa é menor que o intervalo entre mensagens, então vem uma vez por entrega
        return last is not null && now - last.DeliveredAtUtc is { } gone && gone >= TimeSpan.FromDays(6) && gone < TimeSpan.FromHours(6 * 24 + 40)
            ? new("E a fruteira, como tá? 🍊", "Faz uma semana da sua última feira. Toque para repetir o pedido.", $"/#repetir={last.Id}", Promo) : null;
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
