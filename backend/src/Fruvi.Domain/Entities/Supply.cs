namespace Fruvi.Domain.Entities;

/// <summary>Algo que a equipe precisa conferir sobre um produto. Nunca muda a loja sozinho.</summary>
public sealed class SupplyCheck
{
    public int Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    /// <summary>missing_table = não veio na tabela completa; supplier_out = o fornecedor avisou que acabou.</summary>
    public string Kind { get; set; } = string.Empty;
    public int? SupplierId { get; set; }
    public int? PriceListId { get; set; }
    public string Note { get; set; } = string.Empty;
    /// <summary>open | done</summary>
    public string Status { get; set; } = "open";
    /// <summary>keep = continua à venda; unavailable = marcado como indisponível; back = voltou na tabela.</summary>
    public string Decision { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
}

/// <summary>
/// Uma lista mandada ao fornecedor para um dia de entrega. Cada versão leva só o que mudou desde a anterior,
/// então uma segunda lista nunca faz separar a mesma fruta duas vezes.
/// </summary>
public sealed class SupplyRequest
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    /// <summary>Dia da entrega (AAAA-MM-DD).</summary>
    public string Day { get; set; } = string.Empty;
    public int Number { get; set; }
    /// <summary>open = gerada; sent = alguém confirmou que mandou; void = anulada (os itens voltam a faltar pedir).</summary>
    public string Status { get; set; } = "open";
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string ClosedBy { get; set; } = string.Empty;
    public DateTime? ClosedAtUtc { get; set; }
    public string Note { get; set; } = string.Empty;
    public List<SupplyRequestItem> Items { get; set; } = [];
}

/// <summary>Quantidade positiva = separar a mais; negativa = tirar do que já tinha sido pedido.</summary>
public sealed class SupplyRequestItem
{
    public int Id { get; set; }
    public int SupplyRequestId { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int OrderLineItemId { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

/// <summary>
/// Troca ou diminuição de um item depois do pedido feito. O item original não é reescrito: aqui fica o que mudou,
/// quem pediu, quem autorizou e o efeito no dinheiro.
/// </summary>
public sealed class OrderChange
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int OrderLineItemId { get; set; }
    /// <summary>substitute = outro produto (precisa do sim do cliente); reduce = o mesmo produto, em menor quantidade.</summary>
    public string Kind { get; set; } = "substitute";
    /// <summary>proposed | applied | refused | cancelled</summary>
    public string Status { get; set; } = "proposed";
    public string Reason { get; set; } = string.Empty;
    public string FromProductId { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
    public string FromLabel { get; set; } = string.Empty;
    public int FromQuantity { get; set; }
    public decimal FromTotal { get; set; }
    public decimal? FromCost { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Quantity { get; set; }
    /// <summary>Quanto o item novo custaria hoje na loja.</summary>
    public decimal Total { get; set; }
    public decimal? Cost { get; set; }
    /// <summary>Devolver ao cliente (item novo mais barato). Nunca negativo: diferença a mais não é cobrada.</summary>
    public decimal Refund { get; set; }
    /// <summary>Diferença a mais que a Fruvi absorve.</summary>
    public decimal Absorbed { get; set; }
    public int? AdjustmentId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>app = o próprio cliente respondeu; whatsapp ou phone = a equipe registrou a resposta dele; team = não precisava.</summary>
    public string Channel { get; set; } = string.Empty;
    public string AnsweredBy { get; set; } = string.Empty;
    public DateTime? AnsweredAtUtc { get; set; }
    public string AnswerNote { get; set; } = string.Empty;
    /// <summary>Sobe a cada mudança; duas gravações da mesma versão não passam.</summary>
    public int Version { get; set; } = 1;
}
