namespace Fruvi.Domain.Entities;

/// <summary>M3 — proposta de preço vinda do motor de agentes, aguardando decisão humana no Desk.</summary>
public sealed class AgentProposal
{
    public string Id { get; set; } = string.Empty;           // GUID da proposta no motor
    public string ProductId { get; set; } = string.Empty;
    public string Source { get; set; } = "manual";           // manual | radar
    public long CurrentPriceCents { get; set; }
    public long ProposedPriceCents { get; set; }
    public long CostCents { get; set; }
    public string Note { get; set; } = string.Empty;
    /// <summary>pending | applied | rejected | expired | stale | failed</summary>
    public string Status { get; set; } = "pending";
    public string Detail { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
}

/// <summary>M3 — trilha de auditoria local de tudo que a ponte e a caixa fazem.</summary>
public sealed class BridgeAuditEntry
{
    public long Id { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = string.Empty;
    public string Event { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

/// <summary>M3 — chave geral (kill switch). Linha única, Id = 1.</summary>
public sealed class BridgeControl
{
    public int Id { get; set; } = 1;
    public bool Paused { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string ChangedBy { get; set; } = string.Empty;
    public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;
}
