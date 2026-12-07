using System.Text.Json.Serialization;

namespace Fruvi.Domain.Entities;

public sealed class UserProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Cpf { get; set; } = string.Empty;
    public string Role { get; set; } = "customer"; // "admin" | "customer"
    public string AuthProvider { get; set; } = "local"; // "local" | "google"
    public string? GoogleSub { get; set; }
    public string? AvatarUrl { get; set; }
    /// <summary>Avatar escolhido no app: "personagem|fundo" ou a foto da pessoa (data:image/jpeg). Vazio = foto do Google ou inicial.</summary>
    public string Avatar { get; set; } = string.Empty;
    [JsonIgnore]
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime? LastLoginAtUtc { get; set; }
    [JsonIgnore] public int FailedLoginCount { get; set; }
    [JsonIgnore] public DateTime? LockedUntilUtc { get; set; }
    /// <summary>Sobe a cada troca de senha ou "sair de todos os aparelhos"; token com versao antiga morre.</summary>
    [JsonIgnore] public int TokenVersion { get; set; }
    public string QuizEstilo { get; set; } = "tropicais";
    public string QuizPonto { get; set; } = "hoje";
    public string QuizMomento { get; set; } = "noite";
    public bool QuizCompleted { get; set; }
    public bool NotifyDelivery { get; set; } = true;
    public bool NotifyOffers { get; set; } = true;
    public bool NotifyReplenishment { get; set; } = true;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Token de recuperar senha. Guarda so o hash (SHA-256); uso unico; expira em 30 min.</summary>
public sealed class PasswordResetToken
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? UsedAtUtc { get; set; }
}

public sealed class UserAddress
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string UserId { get; set; } = string.Empty;
    public string Label { get; set; } = "Casa";
    public string Street { get; set; } = string.Empty;
    public string Complement { get; set; } = string.Empty;
    public string Neighborhood { get; set; } = string.Empty;
    public string PlaceType { get; set; } = string.Empty; // "" | "condominio" | "casa"
    public string DropOff { get; set; } = string.Empty;   // "" | "portaria" | "maos"
    public bool IsDefault { get; set; }
}

public sealed class UserPaymentMethod
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string UserId { get; set; } = string.Empty;
    public string Kind { get; set; } = "pix"; // "pix" | "card" | "vr"
    public string Label { get; set; } = "Pix instantâneo";
    public string Subtitle { get; set; } = "Aprovação imediata";
    public bool IsDefault { get; set; }
}

public sealed class UserFavorite
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
