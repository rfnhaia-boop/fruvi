using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class ProfileAndFavoritesEndpoints
{
    public sealed record UpdateProfileRequest(
        string? Name,
        string? Email,
        string? Phone,
        string? Cpf,
        string? QuizEstilo,
        string? QuizPonto,
        string? QuizMomento,
        bool? QuizCompleted,
        bool? NotifyDelivery,
        bool? NotifyOffers,
        bool? NotifyReplenishment,
        string? Avatar = null
    );

    public sealed record UpsertAddressRequest(string? Id, string Label, string Street, string? Complement, string? Neighborhood, bool IsDefault, string? PlaceType = null, string? DropOff = null, string? City = null);
    public sealed record UpsertPaymentRequest(string? Id, string Kind, string Label, string? Subtitle, bool IsDefault);

    public static IEndpointRouteBuilder MapProfileAndFavoritesEndpoints(this IEndpointRouteBuilder app)
    {
        var profileGroup = app.MapGroup("/api/profile").WithTags("Profile").RequireAuthorization("Customer");

        profileGroup.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct);
            var addresses = await db.UserAddresses.AsNoTracking().Where(a => a.UserId == uid).ToListAsync(ct);
            var payments = await db.UserPaymentMethods.AsNoTracking().Where(p => p.UserId == uid).ToListAsync(ct);
            return Results.Ok(new { profile, addresses, payments });
        });

        profileGroup.MapPut("/", async (
            HttpContext ctx,
            UpdateProfileRequest req,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var p = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (p is null) return Results.Unauthorized();

            if (!string.IsNullOrWhiteSpace(req.Name)) p.Name = OrderEndpoints.Truncate(req.Name, 120)!;
            if (!string.IsNullOrWhiteSpace(req.Email))
            {
                var newEmail = req.Email.Trim().ToLowerInvariant();
                if (!string.Equals(newEmail, p.Email, StringComparison.OrdinalIgnoreCase))
                {
                    // Conta Google: o e-mail é o do Google (trocar abriria brecha para vincular outra conta).
                    if (p.AuthProvider == "google")
                        return Results.BadRequest(new { error = "O e-mail de conta Google não pode ser alterado aqui." });
                    if (!AuthEndpoints.IsValidEmail(newEmail))
                        return Results.BadRequest(new { error = "Informe um e-mail válido." });
                    if (await db.UserProfiles.AnyAsync(u => u.Id != uid && u.Email.ToLower() == newEmail, ct))
                        return Results.Conflict(new { error = "Este e-mail já está em uso por outra conta." });
                    p.Email = newEmail;
                }
            }
            if (!string.IsNullOrWhiteSpace(req.Phone)) p.Phone = OrderEndpoints.Truncate(req.Phone, 30)!;
            if (!string.IsNullOrWhiteSpace(req.Cpf))
            {
                var digits = new string(req.Cpf.Where(char.IsDigit).ToArray());
                if (!IsValidCpf(digits)) return Results.BadRequest(new { error = "CPF inválido." });
                p.Cpf = $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}";
            }
            if (!string.IsNullOrWhiteSpace(req.QuizEstilo)) p.QuizEstilo = OrderEndpoints.Truncate(req.QuizEstilo, 40)!;
            if (!string.IsNullOrWhiteSpace(req.QuizPonto)) p.QuizPonto = OrderEndpoints.Truncate(req.QuizPonto, 40)!;
            if (!string.IsNullOrWhiteSpace(req.QuizMomento)) p.QuizMomento = OrderEndpoints.Truncate(req.QuizMomento, 40)!;
            if (!string.IsNullOrEmpty(req.Avatar))
            {
                if (!AvatarRules.IsValid(req.Avatar)) return Results.BadRequest(new { error = "Avatar inválido ou foto grande demais." });
                p.Avatar = req.Avatar;
            }
            if (req.QuizCompleted.HasValue) p.QuizCompleted = req.QuizCompleted.Value;
            if (req.NotifyDelivery.HasValue) p.NotifyDelivery = req.NotifyDelivery.Value;
            if (req.NotifyOffers.HasValue) p.NotifyOffers = req.NotifyOffers.Value;
            if (req.NotifyReplenishment.HasValue) p.NotifyReplenishment = req.NotifyReplenishment.Value;
            p.UpdatedAtUtc = DateTime.UtcNow;

            if (req.QuizCompleted == true)
            {
                db.InteractionEvents.Add(new UserInteractionEvent
                {
                    UserId = uid,
                    EventType = InteractionEventType.QuizCompleted,
                    QueryOrContext = $"{p.QuizEstilo}|{p.QuizPonto}|{p.QuizMomento}",
                    OccurredAtUtc = DateTime.UtcNow
                });
            }

            await db.SaveChangesAsync(ct);
            await hub.OwnerChangedAsync(uid, new { area = "profile" }, ct);
            return Results.Ok(p);
        });

        profileGroup.MapPost("/addresses", async (HttpContext ctx, UpsertAddressRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            if (string.IsNullOrWhiteSpace(req.Street))
                return Results.BadRequest(new { error = "Informe o endereço." });
            var city = DeliveryCities.Find(req.City);
            if (city.Length == 0 && !string.IsNullOrWhiteSpace(req.City))
                return Results.UnprocessableEntity(new { error = DeliveryCities.Refusal(OrderEndpoints.Truncate(req.City, 60)!), code = "delivery_city" });
            if (await db.UserAddresses.CountAsync(a => a.UserId == uid, ct) >= 20 && string.IsNullOrWhiteSpace(req.Id))
                return Results.BadRequest(new { error = "Limite de 20 endereços." });
            if (req.IsDefault)
            {
                var existing = await db.UserAddresses.Where(a => a.UserId == uid).ToListAsync(ct);
                foreach (var ex in existing) ex.IsDefault = false;
            }

            var id = string.IsNullOrWhiteSpace(req.Id) ? $"addr-{Guid.NewGuid():N}"[..14] : OrderEndpoints.Truncate(req.Id, 40)!;
            var found = await db.UserAddresses.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (found is not null && found.UserId != uid)
            {
                // id já pertence a outro cliente: cria um novo em vez de sobrescrever
                id = $"addr-{Guid.NewGuid():N}"[..14];
                found = null;
            }
            var addr = found;
            if (addr is null) { addr = new UserAddress { Id = id, UserId = uid }; db.UserAddresses.Add(addr); }

            addr.Label = OrderEndpoints.Truncate(req.Label, 40) is { Length: > 0 } lbl ? lbl : "Casa";
            addr.Street = OrderEndpoints.Truncate(req.Street, 200)!;
            addr.Complement = OrderEndpoints.Truncate(req.Complement, 120) ?? string.Empty;
            addr.Neighborhood = (city.Length > 0 ? DeliveryCities.Join(req.Neighborhood, city) : OrderEndpoints.Truncate(req.Neighborhood, 120)) ?? string.Empty;
            addr.IsDefault = req.IsDefault;
            // sem tipo no pedido = tela antiga de endereços: mantém o que já estava salvo
            if (req.PlaceType is "condominio" or "casa")
            {
                addr.PlaceType = req.PlaceType;
                // fruta fresca: a entrega é sempre em mãos, em casa ou em condomínio (mesmo que um app antigo mande "portaria")
                addr.DropOff = "maos";
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(addr);
        });

        profileGroup.MapDelete("/addresses/{id}", async (HttpContext ctx, string id, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var addr = await db.UserAddresses.FirstOrDefaultAsync(a => a.Id == id && a.UserId == uid, ct);
            if (addr is null) return Results.NotFound();
            db.UserAddresses.Remove(addr);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        profileGroup.MapPatch("/addresses/{id}/default", async (HttpContext ctx, string id, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var all = await db.UserAddresses.Where(a => a.UserId == uid).ToListAsync(ct);
            var target = all.FirstOrDefault(a => a.Id == id);
            if (target is null) return Results.NotFound();
            foreach (var a in all) a.IsDefault = a.Id == id;
            var cfg = await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(target);
        });

        profileGroup.MapPost("/payments", async (HttpContext ctx, UpsertPaymentRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            if (req.IsDefault)
            {
                var existing = await db.UserPaymentMethods.Where(p => p.UserId == uid).ToListAsync(ct);
                foreach (var ex in existing) ex.IsDefault = false;
            }

            var kind = (req.Kind ?? string.Empty).Trim().ToLowerInvariant();
            if (kind is not ("pix" or "card" or "vr"))
                return Results.BadRequest(new { error = "Tipo de pagamento inválido." });
            // Nunca guardamos número de cartão: só o apelido (ex.: "Visa •••• 4912"). Bloqueia sequências longas de dígitos.
            var label = OrderEndpoints.Truncate(req.Label, 60) ?? string.Empty;
            if (System.Text.RegularExpressions.Regex.IsMatch(label + " " + (req.Subtitle ?? ""), @"\d{7,}"))
                return Results.BadRequest(new { error = "Não envie o número do cartão; só os 4 últimos dígitos." });

            var id = string.IsNullOrWhiteSpace(req.Id) ? $"pay-{Guid.NewGuid():N}"[..14] : OrderEndpoints.Truncate(req.Id, 40)!;
            var existingPay = await db.UserPaymentMethods.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (existingPay is not null && existingPay.UserId != uid) { id = $"pay-{Guid.NewGuid():N}"[..14]; existingPay = null; }
            var pay = existingPay;
            if (pay is null) { pay = new UserPaymentMethod { Id = id, UserId = uid }; db.UserPaymentMethods.Add(pay); }

            pay.Kind = kind;
            pay.Label = label;
            pay.Subtitle = OrderEndpoints.Truncate(req.Subtitle, 60) ?? string.Empty;
            pay.IsDefault = req.IsDefault;

            await db.SaveChangesAsync(ct);
            return Results.Ok(pay);
        });

        profileGroup.MapDelete("/payments/{id}", async (HttpContext ctx, string id, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var pay = await db.UserPaymentMethods.FirstOrDefaultAsync(p => p.Id == id && p.UserId == uid, ct);
            if (pay is null) return Results.NotFound();
            db.UserPaymentMethods.Remove(pay);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        profileGroup.MapPatch("/payments/{id}/default", async (HttpContext ctx, string id, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var all = await db.UserPaymentMethods.Where(p => p.UserId == uid).ToListAsync(ct);
            var target = all.FirstOrDefault(p => p.Id == id);
            if (target is null) return Results.NotFound();
            foreach (var p in all) p.IsDefault = p.Id == id;
            await db.SaveChangesAsync(ct);
            return Results.Ok(target);
        });

        // Favorites ("Gostei") endpoints — isolated per authenticated user & feeding live telemetry to Algorithm!
        var favGroup = app.MapGroup("/api/favorites").WithTags("Favorites").RequireAuthorization("Customer");

        favGroup.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var favIds = await db.UserFavorites.AsNoTracking()
                .Where(f => f.UserId == uid)
                .OrderByDescending(f => f.CreatedAtUtc)
                .Select(f => f.ProductId)
                .ToListAsync(ct);

            var products = await db.Products.AsNoTracking()
                .Where(p => favIds.Contains(p.Id))
                .ToListAsync(ct);

            return Results.Ok(new { userId = uid, favoriteIds = favIds, products });
        });

        favGroup.MapPost("/{productId}", async (HttpContext ctx, string productId, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            if (!await db.Products.AnyAsync(p => p.Id == productId, ct)) return Results.NotFound();
            var exists = await db.UserFavorites.AnyAsync(f => f.UserId == uid && f.ProductId == productId, ct);
            if (!exists)
            {
                db.UserFavorites.Add(new UserFavorite { UserId = uid, ProductId = productId });
                db.InteractionEvents.Add(new UserInteractionEvent
                {
                    UserId = uid,
                    ProductId = productId,
                    EventType = InteractionEventType.Favorite,
                    OccurredAtUtc = DateTime.UtcNow
                });
                await db.SaveChangesAsync(ct);
                await hub.OwnerChangedAsync(uid, new { area = "favorites", productId, liked = true }, ct);
            }
            return Results.Ok(new { userId = uid, productId, liked = true });
        });

        favGroup.MapDelete("/{productId}", async (HttpContext ctx, string productId, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var fav = await db.UserFavorites.FirstOrDefaultAsync(f => f.UserId == uid && f.ProductId == productId, ct);
            if (fav is not null)
            {
                db.UserFavorites.Remove(fav);
                db.InteractionEvents.Add(new UserInteractionEvent
                {
                    UserId = uid,
                    ProductId = productId,
                    EventType = InteractionEventType.Unfavorite,
                    OccurredAtUtc = DateTime.UtcNow
                });
                await db.SaveChangesAsync(ct);
                await hub.OwnerChangedAsync(uid, new { area = "favorites", productId, liked = false }, ct);
            }
            return Results.Ok(new { userId = uid, productId, liked = false });
        });

        return app;
    }

    internal static bool IsValidCpf(string digits)
    {
        if (digits.Length != 11 || digits.Distinct().Count() == 1) return false;
        int Calc(int len)
        {
            var sum = 0;
            for (var i = 0; i < len; i++) sum += (digits[i] - '0') * (len + 1 - i);
            var r = sum % 11;
            return r < 2 ? 0 : 11 - r;
        }
        return Calc(9) == digits[9] - '0' && Calc(10) == digits[10] - '0';
    }
}
