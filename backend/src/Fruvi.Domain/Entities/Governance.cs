namespace Fruvi.Domain.Entities;

/// <summary>Pessoa da equipe. O que ela pode fazer é a lista de permissões; o papel é só o ponto de partida.</summary>
public sealed class StaffMember
{
    public string UserId { get; set; } = string.Empty;
    public string Role { get; set; } = "operation";
    public string PermissionsCsv { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>Trilha de ações administrativas. Só se acrescenta; nunca muda nem apaga.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string ActorId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string Entity { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string Before { get; set; } = string.Empty;
    public string After { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Result { get; set; } = "ok";
}

/// <summary>Ajuste parcial sobre um pedido (o que a Fruvi deve devolver). Não movimenta dinheiro.</summary>
public sealed class FinancialAdjustment
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty; // unavailable | weight | missing | substitution | return | commercial
    public string ProductId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Note { get; set; } = string.Empty;
    public string Status { get; set; } = "pending"; // pending | settled | void
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime? ClosedAtUtc { get; set; }
    public string ClosedBy { get; set; } = string.Empty;
    public string ClosingNote { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
}
