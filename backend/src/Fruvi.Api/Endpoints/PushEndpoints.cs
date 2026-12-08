using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Fruvi.Api.Auth;
using Fruvi.Api.Push;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public sealed record PushSubscribeRequest(string? Endpoint, string? P256dh, string? Auth, bool Team = false);
public sealed record PushRemoveRequest(string? Endpoint, bool Team = false);
public sealed record PushPromosRequest(bool On);

public static class PushEndpoints
{
    // O mesmo aparelho pode ser cliente e equipe: são duas inscrições separadas
    private static string DeviceId(string endpoint, bool team) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((team ? "team|" : "") + endpoint))).ToLowerInvariant();

    public static IEndpointRouteBuilder MapPushEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/push/key", async (FruviDbContext db, CancellationToken ct) =>
        {
            using var key = await PushKeys.LoadAsync(db, ct);
            return Results.Ok(new { key = WebPushCrypto.Encode(WebPushCrypto.PublicPoint(key.ExportParameters(false))) });
        }).WithTags("Push");

        var group = app.MapGroup("/api/push").WithTags("Push").RequireAuthorization("Customer");

        group.MapPost("/devices", async (PushSubscribeRequest req, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var (endpoint, p256dh, auth) = (req.Endpoint ?? "", req.P256dh ?? "", req.Auth ?? "");
            if (!WebPushCrypto.IsPushEndpoint(endpoint) || p256dh.Length > 120 || auth.Length > 40 || !WebPushCrypto.IsValidSubscription(p256dh, auth))
                return Results.BadRequest(new { error = "Este aparelho não conseguiu ativar os avisos." });
            if (req.Team && !ctx.User.HasClaim(ClaimTypes.Role, "admin")) return Results.Forbid();

            var uid = ctx.GetFruviUserId()!;
            var id = DeviceId(endpoint, req.Team);
            var device = await db.PushDevices.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (device is null)
            {
                var mine = await db.PushDevices.Where(d => d.UserId == uid).OrderBy(d => d.CreatedAtUtc).ToListAsync(ct);
                if (mine.Count >= 10) db.PushDevices.Remove(mine[0]);
                device = new PushDevice { Id = id, Endpoint = endpoint, Team = req.Team, CreatedAtUtc = DateTime.UtcNow, Promos = mine.All(d => d.Promos) };
                db.PushDevices.Add(device);
            }
            (device.UserId, device.P256dh, device.Auth) = (uid, p256dh, auth);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { promos = device.Promos });
        });

        group.MapPost("/devices/remove", async (PushRemoveRequest req, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            var id = DeviceId(req.Endpoint ?? "", req.Team);
            await db.PushDevices.Where(d => d.Id == id && d.UserId == uid).ExecuteDeleteAsync(ct);
            return Results.Ok();
        });

        group.MapPut("/promos", async (PushPromosRequest req, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var uid = ctx.GetFruviUserId();
            await db.PushDevices.Where(d => d.UserId == uid && !d.Team).ExecuteUpdateAsync(s => s.SetProperty(d => d.Promos, req.On), ct);
            return Results.Ok(new { promos = req.On });
        });

        return app;
    }
}
