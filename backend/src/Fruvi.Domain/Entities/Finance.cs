namespace Fruvi.Domain.Entities;

// Economia do pedido fica em tabelas próprias: o pedido devolvido ao cliente nunca carrega custo, fornecedor ou taxa.

/// <summary>Retrato das taxas e custos do pedido no dia da venda (OrderSnapshot). Mudar a política depois não mexe aqui.</summary>
public sealed class OrderFinancialSnapshot
{
    public string OrderId { get; set; } = string.Empty;
    public int PolicyVersion { get; set; }
    public decimal? PixFeePct { get; set; }
    public decimal? CardFeePct { get; set; }
    public decimal? CashFeePct { get; set; }
    public decimal? InstallmentFeePct { get; set; }
    public decimal? TaxPct { get; set; }
    public decimal? PackagingEstimate { get; set; }
    public decimal? LogisticsEstimate { get; set; }
    public decimal? OtherCostPerUnit { get; set; }
    // valores reais informados depois pela equipe; nulo = continua a estimativa
    public decimal? TaxConfirmed { get; set; }
    public decimal? PackagingConfirmed { get; set; }
    public decimal? LogisticsConfirmed { get; set; }
    public decimal? OtherConfirmed { get; set; }
    public string ConfirmedBy { get; set; } = string.Empty;
    public DateTime? ConfirmedAtUtc { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public int Version { get; set; } = 1;
}

/// <summary>O que cada item custava quando foi vendido.</summary>
public sealed class OrderCostEntry
{
    public long Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int OrderLineItemId { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string SaleMode { get; set; } = "kg";
    /// <summary>Porção vendida ("500g", "1 kg", "Caixa fechada", "1 un").</summary>
    public string CommercialUnit { get; set; } = string.Empty;
    public int Quantity { get; set; }
    /// <summary>Quantas unidades de custo a linha consumiu (ex.: 500 g de um produto "1 kg" = 0,5).</summary>
    public decimal CostQuantity { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? ExpectedUnitCost { get; set; }
    public decimal? ConfirmedUnitCost { get; set; }
    /// <summary>approved_table, manual, purchase, revert, product (cadastro sem histórico), box, confirmed, unknown.</summary>
    public string CostSource { get; set; } = "unknown";
    /// <summary>Preço de catálogo da porção, antes de promoção e descontos.</summary>
    public decimal ListPrice { get; set; }
    /// <summary>Promoção da linha mais a parte dela no desconto automático e no cupom.</summary>
    public decimal DiscountAmount { get; set; }
    /// <summary>Quanto a linha faturou depois de todos os descontos.</summary>
    public decimal NetRevenue { get; set; }
    public int SupplierId { get; set; }
    public int PriceListId { get; set; }
    public long CostHistoryId { get; set; }
    public decimal? SupplierListPrice { get; set; }
    public int PolicyVersion { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public string ConfirmedBy { get; set; } = string.Empty;
    public DateTime? ConfirmedAtUtc { get; set; }
    public string ConfirmNote { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
}

public sealed class PaymentFinancialRecord
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string ProviderPaymentId { get; set; } = string.Empty;
    public decimal GrossAmount { get; set; }
    /// <summary>Taxa que saiu do nosso bolso; nulo = ainda não confirmada.</summary>
    public decimal? FeeAmount { get; set; }
    public decimal? NetAmount { get; set; }
    public decimal RefundedAmount { get; set; }
    public string Method { get; set; } = string.Empty;
    public string PaymentType { get; set; } = string.Empty;
    public int? Installments { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public DateTime? ReleaseExpectedAtUtc { get; set; }
    /// <summary>unknown, pending ou released (só o provedor confirma a liberação).</summary>
    public string ReleaseStatus { get; set; } = "unknown";
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>pending, confirmed, review ou unavailable.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>provider, simulated ou manual.</summary>
    public string Source { get; set; } = string.Empty;
    public DateTime? ProviderUpdatedAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? LastCheckedAtUtc { get; set; }
    public string ReviewNote { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public int Version { get; set; } = 1;
    public List<PaymentFeeComponent> Components { get; set; } = [];
}

/// <summary>Cada tarifa como o provedor informou. A lista é a situação atual da cobrança.</summary>
public sealed class PaymentFeeComponent
{
    public int Id { get; set; }
    public int RecordId { get; set; }
    public int Seq { get; set; }
    public string ProviderType { get; set; } = string.Empty;
    public string Payer { get; set; } = string.Empty;
    /// <summary>processing, financing, application, discount, shipping ou unknown.</summary>
    public string Kind { get; set; } = "unknown";
    public decimal Amount { get; set; }
}

/// <summary>Detalhe de uma devolução; o dinheiro em si fica no FinancialAdjustment ligado.</summary>
public sealed class ReturnDetail
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int? AdjustmentId { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    /// <summary>requested, pending, done ou rejected.</summary>
    public string State { get; set; } = "requested";
    /// <summary>Tarifa que o provedor devolveu.</summary>
    public decimal? FeeRecovered { get; set; }
    /// <summary>pending_assessment, recovered, lost, discarded ou none.</summary>
    public string GoodsState { get; set; } = "pending_assessment";
    /// <summary>Custo da mercadoria que voltou em condição de uso. Não mexe no estoque sozinho.</summary>
    public decimal? RecoveredValue { get; set; }
    public decimal? LossValue { get; set; }
    public string Note { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string ClosedBy { get; set; } = string.Empty;
    public DateTime? ClosedAtUtc { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class Expense
{
    public int Id { get; set; }
    /// <summary>Junta as parcelas mensais de uma mesma despesa recorrente.</summary>
    public string SeriesId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "outros";
    public decimal Amount { get; set; }
    /// <summary>Mês a que a despesa pertence (dia 1).</summary>
    public DateOnly Competence { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateOnly? PaidDate { get; set; }
    /// <summary>none ou monthly.</summary>
    public string Recurrence { get; set; } = "none";
    public string Responsible { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    /// <summary>open, paid ou cancelled.</summary>
    public string Status { get; set; } = "open";
    /// <summary>Já entra no custo de cada pedido (embalagem, frete): não conta de novo como despesa fixa.</summary>
    public bool InOrders { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public int Version { get; set; } = 1;
}

public sealed class ExpenseRevision
{
    public int Id { get; set; }
    public int ExpenseId { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string By { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Before { get; set; } = string.Empty;
    public string After { get; set; } = string.Empty;
}

/// <summary>Fato financeiro que chegou do provedor ou que uma pessoa decidiu. Só se acrescenta: nunca muda nem é apagado.</summary>
public sealed class FinancialEvent
{
    public long Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string ProviderPaymentId { get; set; } = string.Empty;
    /// <summary>gateway_refund, fee_adjusted (positivo = tarifa que voltou), refund_same ou refund_apart (decisão de uma pessoa).</summary>
    public string Kind { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    /// <summary>provider, simulated ou manual.</summary>
    public string Source { get; set; } = string.Empty;
    /// <summary>Impede registrar o mesmo fato duas vezes.</summary>
    public string Key { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}
