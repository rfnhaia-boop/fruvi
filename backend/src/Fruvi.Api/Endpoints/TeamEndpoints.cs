using Fruvi.Api.Auth;
using Fruvi.Api.Push;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>O que o app de celular da equipe precisa e o resto da API não entrega.</summary>
public sealed record TeamAskRequest(string? Name, string? Email, string? Password);
public sealed record TeamGoogleRequest(string? IdToken);
public sealed record TeamLinkRequest(string? Token);
public sealed record TeamDecideRequest(string? Token, bool Approve);
public sealed record TeamChoiceRequest(bool Approve);

public static class TeamEndpoints
{
    public static IEndpointRouteBuilder MapTeamEndpoints(this IEndpointRouteBuilder app)
    {
        // Quem já comprou, com o telefone para chamar no WhatsApp. Só para a equipe.
        app.MapGet("/api/team/customers", async (FruviDbContext db, CancellationToken ct) =>
        {
            var orders = await db.Orders.AsNoTracking()
                .Select(o => new { o.UserId, o.CustomerName, o.Total, o.Stage, o.PaymentStatus })
                .ToListAsync(ct);
            var ids = orders.Select(o => o.UserId).Distinct().ToList();
            var users = await db.UserProfiles.AsNoTracking().Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Phone }).ToDictionaryAsync(u => u.Id, ct);
            var addresses = await db.UserAddresses.AsNoTracking().Where(a => ids.Contains(a.UserId))
                .OrderByDescending(a => a.IsDefault).Select(a => new { a.UserId, a.Neighborhood }).ToListAsync(ct);

            return Results.Ok(orders.GroupBy(o => o.UserId).Select(g =>
            {
                var bought = g.Where(o => o.Stage != OrderStage.Recusado && o.PaymentStatus is "paid" or "none").ToList();
                users.TryGetValue(g.Key, out var user);
                return new
                {
                    userId = g.Key,
                    name = user?.Name ?? g.First().CustomerName,
                    phone = user?.Phone ?? string.Empty,
                    neighborhood = addresses.FirstOrDefault(a => a.UserId == g.Key)?.Neighborhood ?? string.Empty,
                    orders = bought.Count,
                    total = bought.Sum(o => o.Total)
                };
            }).OrderByDescending(c => c.total));
        }).WithTags("Team").RequireAuthorization("AdminOnly");

        // Criar conta da equipe: cria (ou confere) a conta, mas o acesso só vem depois da aprovação.
        app.MapPost("/api/team/request", async (TeamAskRequest req, HttpContext ctx, FruviDbContext db, IEmailSender mail, IConfiguration config, IJwtTokenService jwt, CancellationToken ct) =>
        {
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            var name = OrderEndpoints.Truncate(req.Name, 120) ?? string.Empty;
            if (name.Length < 2) return Results.BadRequest(new { error = "Escreva seu nome." });
            if (!AuthEndpoints.IsValidEmail(email)) return Results.BadRequest(new { error = "Informe um e-mail válido." });
            var password = req.Password ?? string.Empty;
            var now = DateTime.UtcNow;

            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);
            if (user is null)
            {
                if (AuthEndpoints.ValidateNewPassword(password) is { } error) return Results.BadRequest(new { error });
                user = new UserProfile
                {
                    Id = $"user-{Guid.NewGuid():N}"[..13], Name = name, Email = email, Phone = string.Empty, Cpf = string.Empty,
                    Role = "customer", AuthProvider = "local", PasswordHash = PasswordHasher.Hash(password), UpdatedAtUtc = now
                };
                db.UserProfiles.Add(user);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                // e-mail que já tem conta: só pede acesso quem sabe a senha dela (mesma trava do login)
                if (user.LockedUntilUtc is { } until && until > now) return AuthEndpoints.LockedResponse(ctx, until - now);
                if (password.Length > 128 || !PasswordHasher.Verify(password, user.PasswordHash))
                {
                    user.FailedLoginCount++;
                    var lockFor = LoginThrottle.LockFor(user.FailedLoginCount);
                    if (lockFor > TimeSpan.Zero) user.LockedUntilUtc = now + lockFor;
                    await db.SaveChangesAsync(ct);
                    return Results.Conflict(new { error = "Esse e-mail já tem conta na Fruvi. Use a senha dela ou toque em Esqueci a senha." });
                }
                user.FailedLoginCount = 0;
                user.LockedUntilUtc = null;
                await db.SaveChangesAsync(ct);
            }

            var outcome = await TeamAccess.AskAsync(db, mail, config, user, now, ct);
            if (outcome.Error is not null) return Results.Json(new { error = outcome.Error }, statusCode: StatusCodes.Status429TooManyRequests);
            // quem ainda espera recebe um acesso de cliente, só para acompanhar o pedido e ligar o aviso
            var token = outcome.Status == TeamAccess.Pending ? jwt.GenerateToken(user, out _) : null;
            return Results.Ok(new { status = outcome.Status, ownerWarned = outcome.OwnerWarned, token });
        }).WithTags("Team").RequireRateLimiting("auth");

        // Entrar pelo Google: quem é da equipe entra; quem não é vira um pedido, igual ao do e-mail.
        app.MapPost("/api/team/google", async (TeamGoogleRequest req, FruviDbContext db, IGoogleTokenVerifier google, ISessionVersionStore sessions,
            IEmailSender mail, IConfiguration config, IJwtTokenService jwt, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.IdToken) || req.IdToken.Length > 4096)
                return Results.BadRequest(new { error = "IdToken do Google é obrigatório." });
            var clientId = await AuthEndpoints.ResolveGoogleClientIdAsync(config, db, ct);
            if (string.IsNullOrWhiteSpace(clientId))
                return Results.Json(new { error = "Login com Google não está configurado." }, statusCode: StatusCodes.Status503ServiceUnavailable);

            GoogleIdentity? identity;
            try { identity = await google.VerifyAsync(req.IdToken, clientId, ct); }
            catch (Exception) { return Results.Json(new { error = "O Google não respondeu. Tente de novo." }, statusCode: StatusCodes.Status503ServiceUnavailable); }
            if (identity is null)
                return Results.Json(new { error = "O login do Google venceu. Toque no botão de novo." }, statusCode: StatusCodes.Status401Unauthorized);

            var result = await GoogleSignIn.ResolveAsync(db, identity, ct);
            if (result.User is not { } user)
                return Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status401Unauthorized);
            // quem chega pelo app da equipe não é cliente novo: não manda o e-mail de boas-vindas da loja
            foreach (var welcome in db.ChangeTracker.Entries<EmailLog>().Where(e => e.State == EntityState.Added).ToList())
                welcome.State = EntityState.Detached;
            await db.SaveChangesAsync(ct);
            sessions.Invalidate(user.Id);

            if (user.Role == "admin")
                return Results.Ok(new { status = TeamAccess.Approved, ownerWarned = true, token = (string?)jwt.GenerateToken(user, out _) });

            var outcome = await TeamAccess.AskAsync(db, mail, config, user, DateTime.UtcNow, ct);
            if (outcome.Error is not null) return Results.Json(new { error = outcome.Error }, statusCode: StatusCodes.Status429TooManyRequests);
            var token = outcome.Status == TeamAccess.Pending ? jwt.GenerateToken(user, out _) : null;
            return Results.Ok(new { status = outcome.Status, ownerWarned = outcome.OwnerWarned, token });
        }).WithTags("Team").RequireRateLimiting("auth");

        app.MapGet("/api/team/access", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(new { status = await TeamAccess.StatusAsync(db, ctx.GetFruviUserId()!, ct) }))
            .WithTags("Team").RequireAuthorization("Customer");

        // Link do e-mail: primeiro mostra quem é, e só o toque no botão decide (robô de e-mail não aprova nada).
        app.MapPost("/api/team/review", async (TeamLinkRequest req, FruviDbContext db, CancellationToken ct) =>
            await TeamAccess.FindAsync(db, req.Token, DateTime.UtcNow, ct) is { } found
                ? Results.Ok(new { name = found.User.Name, email = found.User.Email, status = found.Request.Status, askedAtUtc = found.Request.CreatedAtUtc })
                : Results.NotFound(new { error = "Este link venceu ou já foi trocado por um mais novo." }))
            .WithTags("Team").RequireRateLimiting("auth");

        app.MapPost("/api/team/decide", async (TeamDecideRequest req, FruviDbContext db, IEmailSender mail, IPushSender push, IConfiguration config, CancellationToken ct) =>
            await TeamAccess.DecideAsync(db, mail, push, config, req.Token, req.Approve, DateTime.UtcNow, ct) is { } status
                ? Results.Ok(new { status })
                : Results.NotFound(new { error = "Este link venceu ou já foi trocado por um mais novo." }))
            .WithTags("Team").RequireRateLimiting("auth");

        // Dentro do app: a lista de quem está esperando, e o toque de aprovar. Só o dono vê.
        app.MapGet("/api/team/requests", async (HttpContext ctx, FruviDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var owner = TeamAccess.IsOwner(config, await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct));
            var requests = !owner ? [] : await (from r in db.TeamRequests.AsNoTracking()
                                                join u in db.UserProfiles.AsNoTracking() on r.Id equals u.Id
                                                where r.Status == TeamAccess.Pending
                                                orderby r.CreatedAtUtc
                                                select new { userId = u.Id, name = u.Name, email = u.Email, askedAtUtc = r.CreatedAtUtc }).ToArrayAsync(ct);
            return Results.Ok(new { owner, requests });
        }).WithTags("Team").RequireAuthorization("AdminOnly");

        app.MapPost("/api/team/requests/{userId}", async (string userId, TeamChoiceRequest req, HttpContext ctx, FruviDbContext db, IEmailSender mail, IPushSender push, IConfiguration config, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            if (!TeamAccess.IsOwner(config, await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct)))
                return Results.Json(new { error = "Só o responsável pela loja aprova." }, statusCode: StatusCodes.Status403Forbidden);
            return await TeamAccess.DecideByUserAsync(db, mail, push, config, userId, req.Approve, DateTime.UtcNow, ct) is { } status
                ? Results.Ok(new { status })
                : Results.NotFound(new { error = "Esse pedido não existe mais." });
        }).WithTags("Team").RequireAuthorization("AdminOnly");

        // Apita no celular de quem pediu o teste, para saber se o aviso está chegando.
        app.MapPost("/api/team/push-test", async (HttpContext ctx, FruviDbContext db, IPushSender push, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var devices = await db.PushDevices.Where(d => d.Team && d.UserId == uid).ToListAsync(ct);
            var sent = 0;
            foreach (var device in devices)
            {
                var result = await push.SendAsync(device, new PushMessage("Teste de aviso 🔔", "Chegou! Pedido novo e mensagem vão apitar assim.", "/equipe/", "team-test"), ct);
                if (result == PushResult.Sent) sent++;
                else if (result == PushResult.Gone) db.PushDevices.Remove(device);
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { sent });
        }).WithTags("Team").RequireAuthorization("AdminOnly").RequireRateLimiting("auth");

        return app;
    }
}
