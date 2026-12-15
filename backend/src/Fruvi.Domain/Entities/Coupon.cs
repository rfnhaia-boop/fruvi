namespace Fruvi.Domain.Entities;

public sealed class Coupon
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Type { get; set; } = "fixed"; // "fixed" | "pct" | "shipping"
    public decimal Value { get; set; }
    public decimal MinOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Conditions { get; set; } = string.Empty;
    public string Expires { get; set; } = "Tempo limitado";
    public bool Active { get; set; } = true;
    /// <summary>Quando true, o cupom só vale para clientes sem nenhum pedido anterior (ex.: BEMVINDO15).</summary>
    public bool FirstOrderOnly { get; set; }
    /// <summary>Dono do cupom ganho. null = cupom aberto, criado pela equipe.</summary>
    public string? UserId { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
