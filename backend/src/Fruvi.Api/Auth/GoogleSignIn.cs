using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Security;
using Google.Apis.Auth;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Auth;

public sealed record GoogleIdentity(string Sub, string Email, bool EmailVerified, string Name, string? Picture, string? HostedDomain);

public interface IGoogleTokenVerifier
{
    /// <summary>Null = token invalido, vencido ou emitido para outro app.</summary>
    Task<GoogleIdentity?> VerifyAsync(string idToken, string clientId, CancellationToken ct);
}

/// <summary>Confere o token aqui mesmo (assinatura, emissor, validade e Client ID) com as chaves publicas do Google.</summary>
public sealed class GoogleTokenVerifier : IGoogleTokenVerifier
{
    public async Task<GoogleIdentity?> VerifyAsync(string idToken, string clientId, CancellationToken ct)
    {
        try
        {
            var p = await GoogleJsonWebSignature.ValidateAsync(idToken, new GoogleJsonWebSignature.ValidationSettings { Audience = [clientId] });
            return new GoogleIdentity(p.Subject, p.Email ?? "", p.EmailVerified, p.Name ?? "", p.Picture, p.HostedDomain);
        }
        // token torto estoura erros variados; so falha de rede (buscar as chaves do Google) sobe como indisponivel
        catch (Exception ex) when (ex is not (HttpRequestException or OperationCanceledException)) { return null; }
    }
}

public sealed record GoogleSignInResult(UserProfile? User, string? Error, bool PasswordDisabled = false);

public static class GoogleSignIn
{
    /// <summary>Acha, vincula ou cria a conta. Nao salva: quem chama faz o SaveChanges.</summary>
    public static async Task<GoogleSignInResult> ResolveAsync(FruviDbContext db, GoogleIdentity g, CancellationToken ct)
    {
        var email = g.Email.Trim().ToLowerInvariant();
        if (g.Sub.Length == 0 || email.Length == 0 || !g.EmailVerified) return new(null, "Conta Google sem e-mail verificado.");
        var now = DateTime.UtcNow;
        var disabled = false;

        var user = await db.UserProfiles.FirstOrDefaultAsync(u => u.GoogleSub == g.Sub, ct);
        if (user is null)
        {
            user = await db.UserProfiles.FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);
            if (user is not null)
            {
                // O Google so e "dono" do e-mail em contas @gmail.com e de empresa (Workspace).
                if (!email.EndsWith("@gmail.com", StringComparison.Ordinal) && string.IsNullOrEmpty(g.HostedDomain))
                    return new(null, "Já existe uma conta com este e-mail. Entre com e-mail e senha.");
                // O cadastro por e-mail ainda nao confirma o endereco: outra pessoa pode ter criado a conta antes do dono.
                // Por isso a senha antiga e as sessoes abertas caem na hora de vincular (cliente). Equipe/admin e criada por nos.
                if (user.Role == "customer" && user.AuthProvider != "google")
                {
                    user.PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N"));
                    user.TokenVersion++;
                    user.AuthProvider = "google";
                    foreach (var t in await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAtUtc == null).ToListAsync(ct))
                        t.UsedAtUtc = now;
                    disabled = true;
                }
                user.GoogleSub = g.Sub;
            }
        }

        if (user is null)
        {
            user = new UserProfile
            {
                Id = $"user-{Guid.NewGuid():N}"[..13],
                Name = Fruvi.Api.Endpoints.OrderEndpoints.Truncate(g.Name, 120) is { Length: > 0 } clean ? clean : email.Split('@')[0],
                Email = email,
                Role = "customer",
                AuthProvider = "google",
                GoogleSub = g.Sub,
                PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N"))
            };
            db.UserProfiles.Add(user);
            db.EmailLogs.Add(Fruvi.Api.Emails.CustomerEmailWorker.Row(Fruvi.Api.Emails.CustomerEmailWorker.Welcome, user.Id));
            db.UserAddresses.Add(new UserAddress
            {
                Id = $"addr-{Guid.NewGuid():N}"[..10], UserId = user.Id, Label = "Casa",
                Street = "Defina seu endereço de entrega", Complement = "Portaria", Neighborhood = "Jundiaí · SP", IsDefault = true
            });
            db.UserPaymentMethods.Add(new UserPaymentMethod
            {
                Id = $"pay-{Guid.NewGuid():N}"[..10], UserId = user.Id, Kind = "pix",
                Label = "Pix instantâneo", Subtitle = "Aprovação imediata", IsDefault = true
            });
        }

        if (!string.IsNullOrWhiteSpace(g.Picture)) user.AvatarUrl = g.Picture;
        user.FailedLoginCount = 0;
        user.LockedUntilUtc = null;
        user.LastLoginAtUtc = now;
        user.UpdatedAtUtc = now;
        return new(user, null, disabled);
    }
}
