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

/// <summary>Quando a Fruvi entrega, em geral. Uma linha só.</summary>
public sealed class DeliveryCalendar
{
    public int Id { get; set; } = 1;
    /// <summary>Dias da semana atendidos: 0 = domingo ... 6 = sábado.</summary>
    public string Weekdays { get; set; } = "1,2,3,4,5,6";
    /// <summary>Quantos dias de entrega o cliente pode escolher.</summary>
    public int DaysAhead { get; set; } = 5;
    /// <summary>Antecedência mínima em dias corridos: 1 = a partir de amanhã.</summary>
    public int MinLeadDays { get; set; } = 1;
    /// <summary>Horário limite, em minutos desde a meia-noite, no último dia em que ainda dá para pedir. Vazio = vale só o corte de cada horário.</summary>
    public int? OrderUntilMinutes { get; set; }
    public int Version { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Um dia que foge da regra: feriado, bloqueio, abertura extra ou horário especial.</summary>
public sealed class DeliveryException
{
    public int Id { get; set; }
    /// <summary>yyyy-MM-dd. Um registro por dia.</summary>
    public string Date { get; set; } = string.Empty;
    /// <summary>closed = não entrega; open = entrega, com os horários listados (ou todos).</summary>
    public string Kind { get; set; } = "closed";
    public string Name { get; set; } = string.Empty;
    /// <summary>Horários do dia e vagas de cada um: "manha=10,almoco=5". Vazio = os horários normais.</summary>
    public string Slots { get; set; } = string.Empty;
    /// <summary>Último momento para pedir para este dia, em horário de Brasília (yyyy-MM-ddTHH:mm). Vazio = regra normal.</summary>
    public string OrderUntil { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
