namespace Fruvi.Domain.Entities;

// Central do fornecedor. Tudo em tabelas próprias: o pedido do cliente continua sem saber de fornecedor nem de custo.

/// <summary>Conta que entra na central do fornecedor. Não é da equipe: não ganha nenhuma permissão da Fruvi.</summary>
public sealed class SupplierUser
{
    public string UserId { get; set; } = string.Empty;
    public int SupplierId { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>Pedido que um fornecedor separa e entrega.</summary>
public sealed class SupplierOrder
{
    public string OrderId { get; set; } = string.Empty;
    public int SupplierId { get; set; }
    public DateTime AssignedAtUtc { get; set; } = DateTime.UtcNow;
    public int? TripId { get; set; }
    /// <summary>Ordem da parada dentro da saída.</summary>
    public int Position { get; set; }
    /// <summary>Quando a Fruvi acertou este pedido com o fornecedor, e por quanto.</summary>
    public DateTime? PaidAtUtc { get; set; }
    public decimal? PaidAmount { get; set; }
    public string PaidBy { get; set; } = string.Empty;
}

/// <summary>Uma saída para entrega, com um ou vários pedidos.</summary>
public sealed class SupplierTrip
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    /// <summary>Dia da saída (yyyy-MM-dd, fuso de São Paulo) e número dentro do dia.</summary>
    public string Day { get; set; } = string.Empty;
    public int Number { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public string StartedBy { get; set; } = string.Empty;
}

/// <summary>Item que o fornecedor não tem. Uma linha por item do pedido.</summary>
public sealed class SupplierShortage
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int OrderLineItemId { get; set; }
    public string Reason { get; set; } = string.Empty;
    /// <summary>Quantas porções dá para mandar, quando o fornecedor tem menos que o pedido.</summary>
    public int? AvailableQuantity { get; set; }
    /// <summary>open (a Fruvi decide), removed (saiu do pedido) ou kept (continua no pedido).</summary>
    public string Status { get; set; } = "open";
    /// <summary>Quanto o cliente pagou, ou pagaria, por este item.</summary>
    public decimal Refund { get; set; }
    /// <summary>Lançamento da devolução; nulo enquanto o pedido não foi recebido.</summary>
    public int? AdjustmentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
    public string DecidedBy { get; set; } = string.Empty;
}

/// <summary>Celular do fornecedor que recebe aviso de pedido novo. Separado dos aparelhos de cliente e de equipe.</summary>
public sealed class SupplierDevice
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
