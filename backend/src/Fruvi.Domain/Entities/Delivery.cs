namespace Fruvi.Domain.Entities;

/// <summary>Bairro/condomínio atendido. Quem decide o que entra é o Desk; o pedido só vale numa zona ativa.</summary>
public sealed class DeliveryZone
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal DistanceKm { get; set; }
    public string Tier { get; set; } = "Raio Verde";
    public bool Active { get; set; } = true;
    public int SortOrder { get; set; }
}

/// <summary>Janela de entrega (ex.: 07h–09h) com limite de pedidos por dia.</summary>
public sealed class DeliverySlot
{
    public string Id { get; set; } = string.Empty;
    /// <summary>Texto mostrado ao cliente, ex.: "07h–09h".</summary>
    public string Label { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Hora (0–23, fuso de São Paulo) em que a janela começa.</summary>
    public int StartHour { get; set; }
    public int Capacity { get; set; } = 12;
    /// <summary>Quantos minutos antes do início o pedido deixa de ser aceito.</summary>
    public int CutoffMinutes { get; set; } = 120;
    public bool Active { get; set; } = true;
    public int SortOrder { get; set; }
}
