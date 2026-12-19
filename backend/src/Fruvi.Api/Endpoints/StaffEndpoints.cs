using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Equipe, permissões e trilha de auditoria.</summary>
public static class StaffEndpoints
{
    public sealed record MemberRequest(string? Role, List<string>? Permissions, bool? Active, string? Reason);

    public static IEndpointRouteBuilder MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/staff/me", (HttpContext ctx) => Results.Ok(new
        {
            permissions = Permissions.All.Where(ctx.Can).ToArray()
        })).WithTags("Staff").RequireAuthorization("AdminOnly");

        app.MapGet("/api/staff/members", async (FruviDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var members = await (from m in db.StaffMembers.AsNoTracking()
                                 join u in db.UserProfiles.AsNoTracking() on m.UserId equals u.Id
                                 orderby u.Name
                                 select new { m, u }).ToListAsync(ct);
            return Results.Ok(new
            {
                roles = Permissions.Roles,
                permissions = Permissions.All,
                members = members.Select(x => new
                {
                    userId = x.u.Id, name = x.u.Name, email = x.u.Email, role = x.m.Role,
                    permissions = TeamAccess.IsOwner(config, x.u) || x.m.Role == Permissions.Owner ? Permissions.All : Permissions.Parse(x.m.PermissionsCsv),
                    active = x.m.Active, protectedOwner = TeamAccess.IsOwner(config, x.u), x.m.UpdatedAtUtc, x.m.UpdatedBy
                })
            });
        }).WithTags("Staff").RequirePermission(Permissions.TeamManage);

        app.MapPut("/api/staff/members/{userId}", async (string userId, MemberRequest req, HttpContext ctx, FruviDbContext db, IConfiguration config,
            ISessionVersionStore sessions, RealtimeConnections realtime, CancellationToken ct) =>
        {
            var reason = req.Reason?.Trim() ?? "";
            if (reason.Length < 3) return Results.BadRequest(new { error = "Diga o motivo da mudança." });
            if (req.Role is not null && !Permissions.Roles.ContainsKey(req.Role)) return Results.BadRequest(new { error = "Papel desconhecido." });
            if (req.Permissions?.Any(p => !Permissions.All.Contains(p)) == true) return Results.BadRequest(new { error = "Permissão desconhecida." });
            if (userId == ctx.GetFruviUserId()) return Results.Conflict(new { error = "Você não altera o próprio acesso." });

            var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == userId, ct);
            var member = await db.StaffMembers.FirstOrDefaultAsync(m => m.UserId == userId, ct);
            if (user is null || member is null) return Results.NotFound(new { error = "Essa pessoa não é da equipe." });
            if (TeamAccess.IsOwner(config, user)) return Results.Conflict(new { error = "O acesso do responsável pela loja não pode ser mudado aqui." });

            var role = req.Role ?? member.Role;
            var permissions = req.Permissions is not null ? Permissions.Parse(string.Join(",", req.Permissions))
                : req.Role is not null ? Permissions.Roles[role] : Permissions.Parse(member.PermissionsCsv);
            // ninguém dá a outro o que não tem
            if ((role == Permissions.Owner || member.Role == Permissions.Owner) && !ctx.User.HasClaim(StaffAccess.Claim, Permissions.TeamManage))
                return Results.Forbid();
            if (permissions.Any(p => !ctx.Can(p))) return Results.Json(new { error = "Você não pode conceder uma permissão que não tem." }, statusCode: 403);
            var active = req.Active ?? member.Active;
            if (member.Role == Permissions.Owner && (role != Permissions.Owner || !active)
                && !await db.StaffMembers.AnyAsync(m => m.UserId != userId && m.Role == Permissions.Owner && m.Active, ct))
                return Results.Conflict(new { error = "A loja precisa de pelo menos um proprietário." });

            db.ChangeReason = reason;
            member.Role = role;
            member.PermissionsCsv = string.Join(",", permissions);
            member.Active = active;
            member.UpdatedAtUtc = DateTime.UtcNow;
            member.UpdatedBy = db.Actor;
            user.Role = active ? "admin" : "customer";
            user.UpdatedAtUtc = DateTime.UtcNow;
            if (!active)
            {
                user.TokenVersion++; // derruba as sessões abertas
                db.PushDevices.RemoveRange(await db.PushDevices.Where(d => d.UserId == userId && d.Team).ToListAsync(ct));
            }
            await db.SaveChangesAsync(ct);
            sessions.Invalidate(userId);
            realtime.Drop(userId); // reconecta já com o acesso novo
            return Results.NoContent();
        }).WithTags("Staff").RequirePermission(Permissions.TeamManage);

        app.MapGet("/api/audit", async (string? entity, string? entityId, int? take, FruviDbContext db, CancellationToken ct) =>
        {
            var query = db.AuditEntries.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(entity)) query = query.Where(a => a.Entity == entity);
            if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(a => a.EntityId == entityId);
            return Results.Ok(await query.OrderByDescending(a => a.Id).Take(Math.Clamp(take ?? 100, 1, 500)).ToListAsync(ct));
        }).WithTags("Staff").RequirePermission(Permissions.AuditView);

        return app;
    }
}
