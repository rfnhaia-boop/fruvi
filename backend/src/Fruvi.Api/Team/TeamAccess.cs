using System.Security.Cryptography;
using Fruvi.Api.Auth;
using Fruvi.Api.Emails;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Push;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Team;

/// <summary>
/// Pedido de acesso ao app da equipe. Criar a conta não dá acesso: o dono recebe um e-mail
/// e só depois do "Aprovar" a conta vira equipe.
/// </summary>
public static class TeamAccess
{
    public const string Pending = "pending", Approved = "approved", Rejected = "rejected", None = "none";
    private const int MaxPerDay = 10; // ninguém lota a caixa de e-mail do dono
    internal static readonly TimeSpan LinkLife = TimeSpan.FromDays(3);
    private static readonly TimeSpan ResendAfter = TimeSpan.FromMinutes(10);

    /// <summary>Para onde vai o pedido: Team:ApprovalEmail, ou o próprio endereço que envia os e-mails da loja.</summary>
    public static string? OwnerEmail(IConfiguration config)
    {
        var chosen = config["Team:ApprovalEmail"]?.Trim();
        if (!string.IsNullOrWhiteSpace(chosen)) return chosen;
        return System.Net.Mail.MailAddress.TryCreate(config["Email:Smtp:From"] ?? string.Empty, out var from) ? from.Address : null;
    }

    public sealed record Outcome(string Status, bool OwnerWarned, string? Error = null);

    /// <summary>Registra o pedido de um usuário e avisa o dono (sem repetir e-mail a cada toque).</summary>
    public static async Task<Outcome> AskAsync(FruviDbContext db, IEmailSender mail, IConfiguration config, UserProfile user, DateTime now, CancellationToken ct)
    {
        if (user.Role == "admin") return new(Approved, true);

        var request = await db.TeamRequests.FirstOrDefaultAsync(r => r.Id == user.Id, ct);
        if (request is { Status: Rejected } && request.DecidedAtUtc > now.AddDays(-1)) return new(Rejected, true);
        if (request is { Status: Pending, SentAtUtc: not null } && request.SentAtUtc > now - ResendAfter) return new(Pending, true);

        var since = now.AddDays(-1);
        if (request is null && await db.TeamRequests.CountAsync(r => r.CreatedAtUtc > since, ct) >= MaxPerDay)
            return new(None, false, "Muitos pedidos hoje. Fale com o responsável pela loja.");

        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (request is null) db.TeamRequests.Add(request = new TeamRequest { Id = user.Id, CreatedAtUtc = now });
        request.TokenHash = AuthEndpoints.HashToken(raw);
        request.Status = Pending;
        request.ExpiresAtUtc = now + LinkLife;
        request.DecidedAtUtc = null;
        request.SentAtUtc = null;
        // quem entra pela equipe não recebe o "boas-vindas" de cliente no celular
        var welcome = $"{PushWorker.Welcome}:{user.Id}";
        if (!await db.PushLogs.AnyAsync(l => l.Id == welcome, ct))
            db.PushLogs.Add(new PushLog { Id = welcome, Kind = PushWorker.Welcome, UserId = user.Id, CreatedAtUtc = now });
        await db.SaveChangesAsync(ct);

        var warned = false;
        if (OwnerEmail(config) is { } owner)
        {
            // o código vai depois do # para não ficar registrado em log de servidor
            var link = $"{BaseUrl(config)}/equipe/aprovar.html#t={raw}";
            var message = EmailTemplates.TeamAsk(BaseUrl(config), user.Name, user.Email, link);
            warned = await mail.SendAsync(owner, message.Subject, message.Text, ct, message.Html);
        }
        if (warned) { request.SentAtUtc = now; await db.SaveChangesAsync(ct); }
        return new(Pending, warned || !mail.IsConfigured);
    }

    public static async Task<string> StatusAsync(FruviDbContext db, string userId, CancellationToken ct)
    {
        if (await db.UserProfiles.AnyAsync(u => u.Id == userId && u.Role == "admin", ct)) return Approved;
        var status = await db.TeamRequests.Where(r => r.Id == userId).Select(r => r.Status).FirstOrDefaultAsync(ct);
        return status is Pending or Rejected ? status : None;
    }

    /// <summary>O pedido por trás do link do e-mail; nulo se o link não vale (errado ou vencido).</summary>
    public static async Task<(TeamRequest Request, UserProfile User)?> FindAsync(FruviDbContext db, string? token, DateTime now, CancellationToken ct)
    {
        var raw = (token ?? string.Empty).Trim();
        if (raw.Length is < 20 or > 100) return null;
        var hash = AuthEndpoints.HashToken(raw);
        var request = await db.TeamRequests.FirstOrDefaultAsync(r => r.TokenHash == hash, ct);
        if (request is null || request.ExpiresAtUtc < now) return null;
        var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == request.Id, ct);
        return user is null ? null : (request, user);
    }

    /// <summary>Aprova ou recusa. Só vale uma vez: depois o link apenas mostra o que foi decidido.</summary>
    public static async Task<string?> DecideAsync(FruviDbContext db, IEmailSender mail, IPushSender push, IConfiguration config, string? token, bool approve, DateTime now, CancellationToken ct)
    {
        if (await FindAsync(db, token, now, ct) is not { } found) return null;
        return await ApplyAsync(db, mail, push, config, found.Request, found.User, approve, now, ct);
    }

    /// <summary>Quem aprova é só o dono (o e-mail que recebe os pedidos), mesmo havendo outras pessoas na equipe.</summary>
    public static bool IsOwner(IConfiguration config, UserProfile? user) =>
        user is { Role: "admin" } && string.Equals(user.Email, OwnerEmail(config), StringComparison.OrdinalIgnoreCase);

    /// <summary>O mesmo de aprovar pelo e-mail, mas tocado dentro do app.</summary>
    public static async Task<string?> DecideByUserAsync(FruviDbContext db, IEmailSender mail, IPushSender push, IConfiguration config, string userId, bool approve, DateTime now, CancellationToken ct)
    {
        var request = await db.TeamRequests.FirstOrDefaultAsync(r => r.Id == userId, ct);
        var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == userId, ct);
        return request is null || user is null ? null : await ApplyAsync(db, mail, push, config, request, user, approve, now, ct);
    }

    private static async Task<string> ApplyAsync(FruviDbContext db, IEmailSender mail, IPushSender push, IConfiguration config, TeamRequest request, UserProfile user, bool approve, DateTime now, CancellationToken ct)
    {
        if (request.Status != Pending) return request.Status;

        request.Status = approve ? Approved : Rejected;
        request.DecidedAtUtc = now;
        if (approve)
        {
            user.Role = "admin"; user.UpdatedAtUtc = now;
            await StaffAccess.GrantDefaultAsync(db, user.Id, "responsável pela loja", now, ct);
        }
        await db.SaveChangesAsync(ct);
        if (!approve) return request.Status;

        var message = EmailTemplates.TeamApproved(BaseUrl(config), user.Name, $"{BaseUrl(config)}/equipe/");
        await mail.SendAsync(user.Email, message.Subject, message.Text, ct, message.Html);
        foreach (var device in await db.PushDevices.Where(d => d.UserId == user.Id).ToListAsync(ct))
            await push.SendAsync(device, new PushMessage("Acesso liberado ✅", "Toque para entrar no app da equipe.", "/equipe/", "team-access"), ct);
        return request.Status;
    }

    private static string BaseUrl(IConfiguration config) => (config["App:PublicBaseUrl"] is { Length: > 0 } url ? url : "http://localhost:5181").Trim().TrimEnd('/');
}
