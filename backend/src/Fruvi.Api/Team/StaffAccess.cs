using System.Security.Claims;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Team;

/// <summary>
/// O que cada pessoa da equipe pode fazer. É lido do banco a cada requisição, então revogar vale na hora.
/// O responsável pela loja (e-mail de Team:ApprovalEmail, desde que seja de uma conta só) sempre tem tudo,
/// para nunca ficar trancado fora.
/// </summary>
public static class StaffAccess
{
    public const string Claim = "perm";

    public static async Task<string[]> PermissionsAsync(FruviDbContext db, IConfiguration config, string userId, CancellationToken ct)
    {
        var user = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is not { Role: "admin" }) return [];
        if (TeamAccess.IsOwner(config, user) && await IsOnlyOneAsync(db, user.Email, ct)) return Permissions.All;
        var member = await db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == userId, ct);
        if (member is not { Active: true }) return [];
        return member.Role == Permissions.Owner ? Permissions.All : Permissions.Parse(member.PermissionsCsv);
    }

    private static async Task<bool> IsOnlyOneAsync(FruviDbContext db, string email, CancellationToken ct)
    {
        var lower = email.ToLower();
        return await db.UserProfiles.CountAsync(u => u.Role == "admin" && u.Email.ToLower() == lower, ct) == 1;
    }

    /// <summary>Aparelhos da equipe de quem, neste momento, está ativo e tem a permissão.</summary>
    public static async Task<List<PushDevice>> TeamDevicesAsync(FruviDbContext db, IConfiguration config, string permission, CancellationToken ct)
    {
        var devices = await db.PushDevices.Where(d => d.Team).ToListAsync(ct);
        var allowed = new HashSet<string>();
        foreach (var userId in devices.Select(d => d.UserId).Distinct().ToList())
            if ((await PermissionsAsync(db, config, userId, ct)).Contains(permission)) allowed.Add(userId);
        return devices.Where(d => allowed.Contains(d.UserId)).ToList();
    }

    /// <summary>Junta as permissões ao login. Quem foi desativado passa a ser tratado como cliente em todo lugar.</summary>
    public static async Task ApplyAsync(ClaimsPrincipal principal, FruviDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (principal.Identity is not ClaimsIdentity identity || !principal.HasClaim(ClaimTypes.Role, "admin")) return;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var member = await db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == userId, ct);
        var permissions = await PermissionsAsync(db, config, userId, ct);
        if (permissions.Length == 0 && member is not { Active: true })
        {
            foreach (var role in identity.FindAll(ClaimTypes.Role).ToList()) identity.RemoveClaim(role);
            identity.AddClaim(new Claim(ClaimTypes.Role, "customer"));
            return;
        }
        foreach (var p in permissions) identity.AddClaim(new Claim(Claim, p));
    }

    public static bool Can(this HttpContext ctx, string permission) => ctx.User.HasClaim(Claim, permission);

    public static string Policy(string permission) => "perm:" + permission;

    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder
        => builder.RequireAuthorization(Policy(permission));

    /// <summary>Entrada na equipe: começa como Operação (o menor acesso útil); quem já era da equipe volta como estava.</summary>
    public static async Task GrantDefaultAsync(FruviDbContext db, string userId, string by, DateTime now, CancellationToken ct)
    {
        var member = await db.StaffMembers.FirstOrDefaultAsync(m => m.UserId == userId, ct);
        if (member is null)
            db.StaffMembers.Add(new StaffMember
            {
                UserId = userId, Role = Permissions.Operation, PermissionsCsv = string.Join(",", Permissions.Roles[Permissions.Operation]),
                CreatedAtUtc = now, UpdatedAtUtc = now, UpdatedBy = by
            });
        else if (!member.Active) { member.Active = true; member.UpdatedAtUtc = now; member.UpdatedBy = by; }
    }

    /// <summary>Perfil que uma conta antiga receberia. Proposed nulo = falta identificar o proprietário.</summary>
    public sealed record Inherited(string UserId, string Email, string? Proposed);

    /// <summary>
    /// Só leitura: o que a adoção faria. O proprietário precisa ser uma conta, e só uma, com o e-mail de
    /// Team:ApprovalEmail (ou do remetente dos e-mails). Fora do desenvolvimento não há substituto.
    /// </summary>
    public static async Task<List<Inherited>> PreviewAsync(FruviDbContext db, IConfiguration config, CancellationToken ct, bool developmentFallback = false)
    {
        var admins = await db.UserProfiles.AsNoTracking().Where(u => u.Role == "admin").OrderBy(u => u.Id).ToListAsync(ct);
        var matches = admins.Where(a => TeamAccess.IsOwner(config, a)).ToList();
        var owner = matches.Count == 1 ? matches[0].Id
            : developmentFallback && matches.Count == 0 ? admins.FirstOrDefault(a => a.Id == "user-rafael")?.Id : null;
        return admins.Select(a => new Inherited(a.Id, Mask(a.Email),
            owner is null ? null : a.Id == owner ? Permissions.Owner : Permissions.Administrator)).ToList();
    }

    private static string Mask(string email)
    {
        var at = email.IndexOf('@');
        return at < 1 ? "(sem e-mail)" : email[0] + "***" + email[at..];
    }

    /// <summary>
    /// Passagem do modelo antigo (todo mundo "admin") para permissões: só enquanto não houver proprietário
    /// registrado. Sem um proprietário inequívoco ninguém é adotado (e portanto ninguém ganha acesso da equipe)
    /// até a configuração ser corrigida e o app reiniciado. Quem já tem cadastro na equipe continua como está
    /// (só o proprietário é promovido). Nenhuma conta é rebaixada ou apagada.
    /// </summary>
    public static async Task AdoptExistingAsync(FruviDbContext db, IConfiguration config, ILogger log, CancellationToken ct, bool developmentFallback = false)
    {
        if (await db.StaffMembers.AnyAsync(m => m.Role == Permissions.Owner, ct)) return;
        var plan = await PreviewAsync(db, config, ct, developmentFallback);
        if (plan.Count == 0) return;
        if (plan.All(p => p.Proposed != Permissions.Owner))
        {
            log.LogError("Equipe NÃO adotada: proprietário ausente ou ambíguo entre {Count} conta(s). Defina Team__ApprovalEmail com o e-mail de uma única conta da equipe e reinicie. Prévia: dotnet Fruvi.Api.dll previa-equipe", plan.Count);
            return;
        }
        var members = await db.StaffMembers.ToDictionaryAsync(m => m.UserId, ct);
        foreach (var p in plan)
        {
            if (!members.TryGetValue(p.UserId, out var member))
                db.StaffMembers.Add(member = new StaffMember { UserId = p.UserId });
            else if (p.Proposed != Permissions.Owner)
                continue;
            member.Role = p.Proposed!;
            member.PermissionsCsv = string.Join(",", Permissions.Roles[p.Proposed!]);
            member.Active = true;
            member.UpdatedAtUtc = DateTime.UtcNow;
            member.UpdatedBy = "sistema: adoção";
        }
        await db.SaveChangesAsync(ct);
        log.LogWarning("Equipe adotada no modelo de permissões: 1 proprietário, {Others} administrador(es). Revise os perfis herdados.", plan.Count - 1);
    }
}
