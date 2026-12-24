namespace Fruvi.Domain.Entities;

public sealed class Campaign
{
    public string Id { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public string Eyebrow { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Cta { get; set; } = string.Empty;
    public string Tone { get; set; } = "dark";
    public string ImgKey { get; set; } = string.Empty;
    public string ActionScript { get; set; } = string.Empty;
    public decimal DiscountPct { get; set; } = 0m;
    public string ProductIdsCsv { get; set; } = string.Empty;
    /// <summary>Promocao so para quem ainda nao comprou.</summary>
    public bool FirstOrderOnly { get; set; }
    public int SortOrder { get; set; }
}

public sealed class AppConfigSetting
{
    /// <summary>Quantos pedidos "pagar na entrega" um cliente pode ter esperando aceite.</summary>
    public int MaxOpenCashOrders { get; set; } = 3;
    /// <summary>Horas para a equipe aceitar um pedido "pagar na entrega"; 0 = sem prazo.</summary>
    public int CashAcceptHours { get; set; }
    /// <summary>Como a loja trabalha: own (quem tem contagem respeita a contagem) ou on_demand (o fornecedor separa conforme os pedidos).</summary>
    public string SupplyMode { get; set; } = "own";
    public int Id { get; set; } = 1;
    /// <summary>Menor compra que a loja aceita, somando só os produtos. 0 = sem mínimo.</summary>
    public decimal MinOrderValue { get; set; }
    /// <summary>Até qual regra da casa este banco já recebeu (ver HouseRules); cada uma entra uma vez só.</summary>
    public int HouseRulesVersion { get; set; }
    public decimal MinOrderForFreeShipping { get; set; } = 150m;
    public decimal StandardDeliveryFee { get; set; } = 15m;
    public decimal AutoDiscountPct { get; set; } = 0m;
    public decimal GlobalMarkupPct { get; set; } = 70m;
    public string Greeting { get; set; } = "Bom dia";
    public string ActiveAddress { get; set; } = "R. Lauro Nalini, 76";
    public string GeoHubName { get; set; } = "Hub Fruvi · Jundiaí";
    public int GeoRadiusKm { get; set; } = 12;
    public double HubLat { get; set; } = -23.1857;
    public double HubLng { get; set; } = -46.8978;
    public string EtaRange { get; set; } = "25–35 min";
    public string CouponBannerText { get; set; } = string.Empty;
    /// <summary>JSON { "couponRibbon": true, ... } com as seções ligadas/desligadas na home do app.</summary>
    public string SectionsJson { get; set; } = string.Empty;
    /// <summary>JSON do quiz de perfil (perguntas e opções) editado no Desk.</summary>
    public string QuizJson { get; set; } = string.Empty;
    public string? GoogleClientId { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class Conversation
{
    public string Id { get; set; } = string.Empty;
    /// <summary>Dono da conversa (cliente). Vazio = conversa antiga/sem dono, visível só para o admin.</summary>
    public string UserId { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;
    public string IssueTag { get; set; } = string.Empty;
    public string Status { get; set; } = "aberto"; // "aberto" | "alerta" | "resolvido"
    public int Unread { get; set; }
    public List<ChatMessage> Messages { get; set; } = [];
}

public sealed class ChatMessage
{
    public int Id { get; set; }
    public string ConversationId { get; set; } = string.Empty;
    public string From { get; set; } = "client"; // "client" | "agent"
    public string Text { get; set; } = string.Empty;
    public string TimeLabel { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Um aviso por e-mail ("tipo:referência"). Impede mandar duas vezes o mesmo.</summary>
public sealed class EmailLog
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string RefId { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? SentAtUtc { get; set; }
}

/// <summary>Um celular que aceitou receber avisos. Team = aparelho da equipe (pedido novo).</summary>
public sealed class PushDevice
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public bool Team { get; set; }
    public bool Promos { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Um aviso no celular já tratado ("tipo:referência"). Impede repetir.</summary>
public sealed class PushLog
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Quem pediu para entrar no app da equipe. Id = o próprio usuário (um pedido por conta).</summary>
public sealed class TeamRequest
{
    public string Id { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string Status { get; set; } = "pending"; // "pending" | "approved" | "rejected"
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
}

public sealed class PushKey
{
    public int Id { get; set; }
    public string PrivateKey { get; set; } = string.Empty;
}

public sealed class MediaAsset
{
    public string Key { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "image/png";
    public string Group { get; set; } = "frutas";
    public string Label { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
}
