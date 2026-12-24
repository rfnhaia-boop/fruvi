using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Emails;
using System.Text.Json;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class AuthEndpoints
{
    private static readonly string DummyHash = PasswordHasher.Hash("fruvi_constant_time_dummy_secret");

    public sealed record RegisterRequest(string Name, string Email, string Password, string? Phone);
    public sealed record LoginRequest(string Email, string Password);
    public sealed record GoogleAuthRequest(string IdToken);
    public sealed record SaveGoogleProviderRequest(string? GoogleClientId);
    public sealed record ForgotPasswordRequest(string Email);
    public sealed record ResetPasswordRequest(string Token, string NewPassword);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    public const int MinPasswordLength = 8;

    internal static string? ValidateNewPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
            return $"A senha precisa ter pelo menos {MinPasswordLength} caracteres.";
        if (password.Length > 128)
            return "A senha pode ter no máximo 128 caracteres.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "Use letras e números na senha.";
        return null;
    }

    internal static string HashToken(string raw)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));

    internal static IResult LockedResponse(HttpContext ctx, TimeSpan wait)
    {
        var secs = (int)Math.Ceiling(wait.TotalSeconds);
        ctx.Response.Headers["Retry-After"] = secs.ToString();
        var mins = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));
        return Results.Json(new { error = $"Muitas tentativas. Tente de novo em {mins} min ou recupere a senha.", retryAfterSeconds = secs },
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    internal static bool IsValidEmail(string email)
        => email.Length is >= 5 and <= 160
           && System.Net.Mail.MailAddress.TryCreate(email, out var parsed)
           && string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase)
           && email.IndexOf('.', email.IndexOf('@')) > 0;

    internal static async Task<string> ResolveGoogleClientIdAsync(IConfiguration config, FruviDbContext db, CancellationToken ct)
    {
        var envId = config["Auth:GoogleClientId"]?.Trim();
        if (!string.IsNullOrWhiteSpace(envId)) return envId;
        var dbCfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        return dbCfg?.GoogleClientId?.Trim() ?? string.Empty;
    }

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapGet("/providers", async (IConfiguration config, FruviDbContext db, CancellationToken ct) =>
        {
            var envId = config["Auth:GoogleClientId"]?.Trim();
            var dbCfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            var googleClientId = !string.IsNullOrWhiteSpace(envId) ? envId : (dbCfg?.GoogleClientId?.Trim() ?? string.Empty);
            var source = !string.IsNullOrWhiteSpace(envId) ? "env" : (!string.IsNullOrWhiteSpace(googleClientId) ? "database" : "none");

            return Results.Ok(new
            {
                emailPassword = true,
                googleEnabled = !string.IsNullOrWhiteSpace(googleClientId),
                googleClientId,
                googleSource = source
            });
        });

        // Save Google OAuth 2.0 Web Client ID straight into PostgreSQL (activates instantly without Docker restart)
        group.MapPut("/providers/google", async (
            SaveGoogleProviderRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var raw = (req.GoogleClientId ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(raw) &&
                (!raw.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase) || raw.Length < 25 || raw.Length > 180))
            {
                return Results.BadRequest(new { error = "Formato inválido. O Client ID do Google termina com .apps.googleusercontent.com" });
            }

            var cfg = await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (cfg is null)
            {
                cfg = new AppConfigSetting { Id = 1 };
                db.AppConfigSettings.Add(cfg);
            }
            cfg.GoogleClientId = string.IsNullOrWhiteSpace(raw) ? null : raw;
            cfg.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "config", googleEnabled = !string.IsNullOrWhiteSpace(raw) }, ct);

            return Results.Ok(new
            {
                googleEnabled = !string.IsNullOrWhiteSpace(raw),
                googleClientId = raw,
                googleSource = string.IsNullOrWhiteSpace(raw) ? "none" : "database"
            });
        }).RequirePermission(Permissions.ConfigEdit).RequireAuthorization("AdminOnly");

        // Sanitized list of real registered accounts in PostgreSQL (zero PasswordHash or CPF exposure)
        group.MapGet("/users", async (FruviDbContext db, CancellationToken ct) =>
        {
            var users = await db.UserProfiles.AsNoTracking()
                .OrderByDescending(u => u.LastLoginAtUtc ?? u.UpdatedAtUtc)
                .Take(50)
                .Select(u => new
                {
                    u.Id,
                    u.Name,
                    u.Email,
                    u.Role,
                    authProvider = string.IsNullOrWhiteSpace(u.AuthProvider) ? "local" : u.AuthProvider,
                    u.AvatarUrl,
                    hasGoogleLinked = !string.IsNullOrWhiteSpace(u.GoogleSub),
                    u.LastLoginAtUtc,
                    u.UpdatedAtUtc
                })
                .ToListAsync(ct);

            return Results.Ok(users);
        }).RequirePermission(Permissions.CustomersView).RequireAuthorization("AdminOnly");

        group.MapPost("/google", async (
            GoogleAuthRequest req,
            IConfiguration config,
            IGoogleTokenVerifier google,
            FruviDbContext db,
            IJwtTokenService jwt,
            ISessionVersionStore sessions,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.IdToken) || req.IdToken.Length > 4096)
                return Results.BadRequest(new { error = "IdToken do Google é obrigatório." });

            var configuredClientId = await ResolveGoogleClientIdAsync(config, db, ct);
            // Sem Client ID configurado não dá para saber se o token foi emitido para o NOSSO app: recusa.
            if (string.IsNullOrWhiteSpace(configuredClientId))
                return Results.Json(new { error = "Login com Google não está configurado." }, statusCode: StatusCodes.Status503ServiceUnavailable);

            GoogleIdentity? identity;
            try { identity = await google.VerifyAsync(req.IdToken, configuredClientId, ct); }
            catch (Exception)
            {
                return Results.Json(new { error = "Serviço de validação do Google temporariamente indisponível." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            if (identity is null)
                return Results.Json(new { error = "Token do Google inválido ou expirado." }, statusCode: StatusCodes.Status401Unauthorized);

            var result = await GoogleSignIn.ResolveAsync(db, identity, ct);
            if (result.User is not { } user)
                return Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status401Unauthorized);

            await db.SaveChangesAsync(ct);
            sessions.Invalidate(user.Id);
            var token = jwt.GenerateToken(user, out var expiresAtUtc);
            return Results.Ok(new { token, expiresAtUtc, user, provider = "google", passwordDisabled = result.PasswordDisabled });
        }).RequireRateLimiting("auth");

        group.MapPost("/register", async (
            RegisterRequest req,
            FruviDbContext db,
            IJwtTokenService jwt,
            CancellationToken ct) =>
        {
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            var name = OrderEndpoints.Truncate(req.Name, 120) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name) || name.Length < 2)
                return Results.BadRequest(new { error = "Informe seu nome completo." });
            if (name.Length > 120)
                return Results.BadRequest(new { error = "Nome muito longo." });
            if (!IsValidEmail(email))
                return Results.BadRequest(new { error = "Informe um e-mail válido." });
            if (ValidateNewPassword(req.Password) is { } pwdError)
                return Results.BadRequest(new { error = pwdError });

            var exists = await db.UserProfiles.AnyAsync(u => u.Email.ToLower() == email, ct);
            if (exists)
                return Results.Conflict(new { error = "Já existe uma conta cadastrada com este e-mail." });

            var user = new UserProfile
            {
                Id = $"user-{Guid.NewGuid():N}"[..13],
                Name = name,
                Email = email,
                Phone = OrderEndpoints.Truncate(req.Phone, 30) ?? string.Empty,
                Cpf = string.Empty,
                Role = "customer",
                AuthProvider = "local",
                PasswordHash = PasswordHasher.Hash(req.Password),
                LastLoginAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            };

            db.UserProfiles.Add(user);
            db.EmailLogs.Add(Fruvi.Api.Emails.CustomerEmailWorker.Row(Fruvi.Api.Emails.CustomerEmailWorker.Welcome, user.Id));
            db.UserAddresses.Add(new UserAddress
            {
                Id = $"addr-{Guid.NewGuid():N}"[..21],
                UserId = user.Id,
                Label = "Casa",
                Street = "Defina seu endereço de entrega",
                Complement = "Portaria",
                Neighborhood = "Jundiaí · SP",
                IsDefault = true
            });
            db.UserPaymentMethods.Add(new UserPaymentMethod
            {
                Id = $"pay-{Guid.NewGuid():N}"[..20],
                UserId = user.Id,
                Kind = "pix",
                Label = "Pix instantâneo",
                Subtitle = "Aprovação imediata",
                IsDefault = true
            });

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Corrida entre dois cadastros com o mesmo e-mail (índice único no banco).
                return Results.Conflict(new { error = "Já existe uma conta cadastrada com este e-mail." });
            }
            var token = jwt.GenerateToken(user, out var expiresAtUtc);
            return Results.Created("/api/auth/me", new { token, expiresAtUtc, user });
        }).RequireRateLimiting("auth");

        group.MapPost("/login", async (
            HttpContext ctx,
            LoginRequest req,
            FruviDbContext db,
            IJwtTokenService jwt,
            LoginThrottle throttle,
            CancellationToken ct) =>
        {
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || email.Length > 160 || string.IsNullOrWhiteSpace(req.Password) || req.Password.Length > 128)
                return Results.BadRequest(new { error = "Informe e-mail e senha." });

            var now = DateTime.UtcNow;
            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);

            // Conta travada (ou e-mail inexistente travado): mesma resposta, sem olhar a senha.
            var wait = user is not null
                ? (user.LockedUntilUtc is { } lu && lu > now ? lu - now : (TimeSpan?)null)
                : throttle.LockedFor(email, now);
            if (wait is { } w) return LockedResponse(ctx, w);

            var valid = user is not null
                ? PasswordHasher.Verify(req.Password, user.PasswordHash)
                : PasswordHasher.Verify(req.Password, DummyHash);
            if (!valid || user is null)
            {
                if (user is null) throttle.RegisterUnknownFailure(email, now);
                else
                {
                    user.FailedLoginCount++;
                    var lockFor = LoginThrottle.LockFor(user.FailedLoginCount);
                    if (lockFor > TimeSpan.Zero) user.LockedUntilUtc = now + lockFor;
                    await db.SaveChangesAsync(ct);
                }
                return Results.Json(new { error = "E-mail ou senha inválidos." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            user.FailedLoginCount = 0;
            user.LockedUntilUtc = null;
            if (PasswordHasher.NeedsRehash(user.PasswordHash)) user.PasswordHash = PasswordHasher.Hash(req.Password);
            user.LastLoginAtUtc = now;
            await db.SaveChangesAsync(ct);

            var token = jwt.GenerateToken(user, out var expiresAtUtc);
            return Results.Ok(new { token, expiresAtUtc, user });
        }).RequireRateLimiting("auth");

        group.MapGet("/me", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            if (!ctx.IsFruviAuthenticated())
                return Results.Unauthorized();

            var uid = ctx.GetFruviUserId();
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct);
            return user is null ? Results.NotFound() : Results.Ok(user);
        }).RequireAuthorization();

        // O app chama de vez em quando: quem usa não precisa entrar de novo. A equipe não renova.
        group.MapPost("/renew", async (HttpContext ctx, FruviDbContext db, IJwtTokenService jwt, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            if (string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase)) return Results.NoContent();
            var token = jwt.GenerateToken(user, out var expiresAtUtc);
            return Results.Ok(new { token, expiresAtUtc });
        }).RequireAuthorization("Customer");

        group.MapPost("/change-password", async (
            HttpContext ctx,
            ChangePasswordRequest req,
            FruviDbContext db,
            IJwtTokenService jwt,
            ISessionVersionStore sessions,
            CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            // Conta criada pelo Google tem senha aleatória desconhecida: troca de senha não se aplica.
            if (!PasswordHasher.Verify(req.CurrentPassword ?? string.Empty, user.PasswordHash))
                return Results.Json(new { error = "Senha atual incorreta." }, statusCode: StatusCodes.Status401Unauthorized);
            if (ValidateNewPassword(req.NewPassword) is { } pwdError)
                return Results.BadRequest(new { error = pwdError });

            user.PasswordHash = PasswordHasher.Hash(req.NewPassword);
            user.TokenVersion++; // derruba as outras sessoes
            db.PushDevices.RemoveRange(await db.PushDevices.Where(d => d.UserId == user.Id && d.Team).ToListAsync(ct)); // o aparelho se cadastra de novo ao entrar
            user.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            sessions.Invalidate(user.Id);
            var token = jwt.GenerateToken(user, out var expiresAtUtc);
            return Results.Ok(new { token, expiresAtUtc, changed = true });
        }).RequireAuthorization("Customer").RequireRateLimiting("auth");

        // Recuperar senha: resposta SEMPRE igual (existindo ou nao a conta); no maximo 3 pedidos/hora por e-mail.
        group.MapPost("/forgot-password", async (
            ForgotPasswordRequest req,
            FruviDbContext db,
            IEmailSender mail,
            IConfiguration config,
            LoginThrottle throttle,
            IWebHostEnvironment env,
            CancellationToken ct) =>
        {
            var generic = Results.Ok(new { sent = true, message = "Se o e-mail estiver cadastrado, enviamos um link para criar a nova senha." });
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            if (!IsValidEmail(email)) return generic;
            if (!throttle.AllowReset(email, DateTime.UtcNow)) return generic;

            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);
            if (user is null) return generic;

            var raw = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var now = DateTime.UtcNow;
            // invalida pedidos anteriores ainda abertos
            foreach (var old in await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAtUtc == null).ToListAsync(ct))
                old.UsedAtUtc = now;
            db.PasswordResetTokens.Add(new PasswordResetToken
            {
                UserId = user.Id,
                TokenHash = HashToken(raw),
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddMinutes(30)
            });
            await db.SaveChangesAsync(ct);

            var baseUrl = (config["App:PublicBaseUrl"] ?? "http://localhost:5181").TrimEnd('/');
            var message = EmailTemplates.PasswordReset(baseUrl, CustomerEmailWorker.AvatarImage(env.WebRootPath, baseUrl, user.Avatar),
                user.Name, user.Email, $"{baseUrl}/#reset={raw}");
            await mail.SendAsync(user.Email, message.Subject, message.Text, ct, message.Html);
            return generic;
        }).RequireRateLimiting("auth");

        group.MapPost("/reset-password", async (
            ResetPasswordRequest req,
            FruviDbContext db,
            ISessionVersionStore sessions,
            CancellationToken ct) =>
        {
            var raw = (req.Token ?? string.Empty).Trim();
            if (raw.Length is < 20 or > 100)
                return Results.BadRequest(new { error = "Link inválido ou expirado. Peça um novo." });
            if (ValidateNewPassword(req.NewPassword) is { } pwdError)
                return Results.BadRequest(new { error = pwdError });

            var now = DateTime.UtcNow;
            var hash = HashToken(raw);
            var tk = await db.PasswordResetTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
            if (tk is null || tk.UsedAtUtc != null || tk.ExpiresAtUtc < now)
                return Results.BadRequest(new { error = "Link inválido ou expirado. Peça um novo." });
            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == tk.UserId, ct);
            if (user is null)
                return Results.BadRequest(new { error = "Link inválido ou expirado. Peça um novo." });

            tk.UsedAtUtc = now;
            user.PasswordHash = PasswordHasher.Hash(req.NewPassword);
            user.FailedLoginCount = 0;
            user.LockedUntilUtc = null;
            user.TokenVersion++; // derruba todas as sessoes abertas
            db.PushDevices.RemoveRange(await db.PushDevices.Where(d => d.UserId == user.Id && d.Team).ToListAsync(ct)); // o aparelho se cadastra de novo ao entrar
            user.UpdatedAtUtc = now;
            await db.SaveChangesAsync(ct);
            sessions.Invalidate(user.Id);
            return Results.Ok(new { reset = true });
        }).RequireRateLimiting("auth");

        group.MapPost("/logout-all", async (HttpContext ctx, FruviDbContext db, ISessionVersionStore sessions, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            user.TokenVersion++;
            db.PushDevices.RemoveRange(await db.PushDevices.Where(d => d.UserId == user.Id && d.Team).ToListAsync(ct)); // o aparelho se cadastra de novo ao entrar
            user.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            sessions.Invalidate(user.Id);
            return Results.Ok(new { loggedOutAll = true });
        }).RequireAuthorization("Customer").RequireRateLimiting("auth");

        return app;
    }
}
