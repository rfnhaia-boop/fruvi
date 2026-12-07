using Fruvi.Api.Auth;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Emails;

/// <summary>
/// Manda os e-mails do cliente sem tocar no fluxo de pedido: de tempos em tempos olha o que aconteceu
/// (pedido fechado, saiu, entregue, conta nova) e envia o que ainda não foi. Cada aviso tem uma linha em EmailLogs,
/// então não repete nem depois de reiniciar. Só olha as últimas horas, para ligar o envio não disparar o passado.
/// </summary>
public sealed class CustomerEmailWorker(
    IServiceScopeFactory scopes, IEmailSender mail, IConfiguration config, IWebHostEnvironment env,
    ILogger<CustomerEmailWorker> log) : BackgroundService
{
    public const string Welcome = "welcome", Confirmed = "confirmed", OnTheWay = "route", Delivered = "delivered";
    private const int MaxAttempts = 3;

    public static EmailLog Row(string kind, string refId) => new() { Id = $"{kind}:{refId}", Kind = kind, RefId = refId, CreatedAtUtc = DateTime.UtcNow };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var every = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Email:PollSeconds", 20), 1, 600));
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(every, stop); await SendPendingAsync(stop); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogError(ex, "Falha ao preparar os e-mails dos clientes."); }
        }
    }

    public async Task<int> SendPendingAsync(CancellationToken ct)
    {
        var baseUrl = config["App:PublicBaseUrl"]?.Trim().TrimEnd('/');
        if (!mail.IsConfigured || string.IsNullOrEmpty(baseUrl)) return 0;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var now = DateTime.UtcNow;
        var day = now.AddHours(-24);
        var half = now.AddHours(-12);

        var confirmed = await db.Orders.AsNoTracking()
            .Where(o => o.Stage != OrderStage.Recusado
                && ((o.PaymentStatus == "paid" && o.PaidAtUtc > day) || (o.PaymentStatus == "none" && o.CreatedAtUtc > day)))
            .Select(o => o.Id).ToListAsync(ct);
        var route = await db.Orders.AsNoTracking()
            .Where(o => o.Stage == OrderStage.EmRota && o.OutForDeliveryAtUtc > half).Select(o => o.Id).ToListAsync(ct);
        var delivered = await db.Orders.AsNoTracking()
            .Where(o => o.Stage == OrderStage.Entregue && o.DeliveredAtUtc > day).Select(o => o.Id).ToListAsync(ct);

        var wanted = confirmed.Select(id => Row(Confirmed, id))
            .Concat(route.Select(id => Row(OnTheWay, id)))
            .Concat(delivered.Select(id => Row(Delivered, id))).ToList();
        var ids = wanted.Select(w => w.Id).ToList();
        var known = (await db.EmailLogs.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        db.EmailLogs.AddRange(wanted.Where(w => !known.Contains(w.Id)));
        await db.SaveChangesAsync(ct);

        var pending = await db.EmailLogs
            .Where(l => l.SentAtUtc == null && l.Attempts < MaxAttempts && l.CreatedAtUtc > day)
            .OrderBy(l => l.CreatedAtUtc).Take(20).ToListAsync(ct);
        var sent = 0;
        foreach (var row in pending)
        {
            var (to, message) = await BuildAsync(db, row, baseUrl, ct);
            row.Attempts++;
            await db.SaveChangesAsync(ct); // conta a tentativa antes de enviar: queda no meio não vira repetição sem fim
            if (message is null) row.SentAtUtc = DateTime.UtcNow; // não se aplica mais (sem e-mail, aviso desligado...)
            else if (await mail.SendAsync(to!, message.Subject, message.Text, ct, message.Html)) { row.SentAtUtc = DateTime.UtcNow; sent++; }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }

    private async Task<(string? To, EmailMessage? Message)> BuildAsync(FruviDbContext db, EmailLog row, string baseUrl, CancellationToken ct)
    {
        if (row.Kind == Welcome)
        {
            var created = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == row.RefId, ct);
            if (created is null || created.Email.Length == 0) return default;
            string[] favorites = ["morango-organico", "manga-palmer", "banana-prata", "uva-thompson"];
            var products = await db.Products.AsNoTracking().Where(p => p.Active && p.Stock > 0).ToListAsync(ct);
            var picks = products.OrderBy(p => Array.IndexOf(favorites, p.Id) is var i && i >= 0 ? i : 100).ThenBy(p => p.Name).Take(3)
                .Select(p => new EmailItem(ProductImage(baseUrl, p.Id, p), p.Name, p.Unit, EmailTemplates.Money(p.Price))).ToList();
            return (created.Email, EmailTemplates.Welcome(baseUrl, AvatarImage(env.WebRootPath, baseUrl, created.Avatar), created.Name, picks));
        }

        var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == row.RefId, ct);
        if (order is null) return default;
        var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == order.UserId, ct);
        if (user is null || user.Email.Length == 0) return default;
        // O comprovante do pedido sempre vai; os avisos de andamento respeitam a escolha da pessoa.
        if (row.Kind != Confirmed && !user.NotifyDelivery) return default;
        var avatar = AvatarImage(env.WebRootPath, baseUrl, user.Avatar);

        if (row.Kind == OnTheWay)
            return order.Stage == OrderStage.EmRota ? (user.Email, EmailTemplates.OnTheWay(baseUrl, avatar, order)) : default;
        if (row.Kind == Delivered)
            return (user.Email, EmailTemplates.Delivered(baseUrl, avatar, order));

        var productIds = order.LineItems.Select(l => l.ProductId).ToList();
        var byId = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var items = order.LineItems.Select(l => new EmailItem(
            ProductImage(baseUrl, l.ProductId, byId.GetValueOrDefault(l.ProductId)), l.ProductName,
            l.Label.Length > 0 ? $"{l.Quantity}× {l.Label}" : $"{l.Quantity}×",
            EmailTemplates.Money(l.UnitPrice * l.Quantity))).ToList();
        return (user.Email, EmailTemplates.Confirmed(baseUrl, avatar, order, items));
    }

    private string ProductImage(string baseUrl, string productId, Product? product)
    {
        var custom = product?.CustomImageUrl;
        if (custom is not null && custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return custom;
        if (custom is not null && custom.StartsWith('/')) return baseUrl + custom;
        var safe = productId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
        var name = safe && File.Exists(Path.Combine(env.WebRootPath, "email", "p", productId + ".jpg")) ? productId : "_padrao";
        return $"{baseUrl}/email/p/{name}.jpg";
    }

    /// <summary>Avatar do app é "personagem|fundo"; foto própria não vai por e-mail.</summary>
    internal static string? AvatarImage(string webRoot, string baseUrl, string avatar)
    {
        var character = avatar.Split('|')[0];
        if (character.Length is 0 or > 20 || !character.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        return File.Exists(Path.Combine(webRoot, "email", "av", character + ".png")) ? $"{baseUrl}/email/av/{character}.png" : null;
    }
}
