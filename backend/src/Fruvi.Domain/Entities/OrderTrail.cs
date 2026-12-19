namespace Fruvi.Domain.Entities;

/// <summary>Quem mudou o quê num pedido, quando e por quê. Só cresce: nada aqui é apagado.</summary>
public sealed class OrderHistory
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Dinheiro que precisa de uma pessoa: fica aberto até alguém registrar o que fez.</summary>
public sealed class FinancialIssue
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    /// <summary>late_payment, duplicate_payment, cancelled_paid, amount_mismatch, refund_requested, refund_partial, refund_done, under_review.</summary>
    public string Kind { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string ProviderPaymentId { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    /// <summary>"open" ou "resolved".</summary>
    public string Status { get; set; } = "open";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime? ResolvedAtUtc { get; set; }
    public string ResolvedBy { get; set; } = string.Empty;
    public string Resolution { get; set; } = string.Empty;
}
