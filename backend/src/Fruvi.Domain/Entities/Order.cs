using Fruvi.Domain.Enums;

namespace Fruvi.Domain.Entities;

public sealed class Order
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string DeliveryPlace { get; set; } = "Condomínio · Em mãos";
    public string DeliveryWindow { get; set; } = "Amanhã · 08h às 13h";
    /// <summary>Dia da entrega (yyyy-MM-dd, fuso de São Paulo) e janela escolhida; usados no limite de pedidos por janela.</summary>
    public string DeliveryDate { get; set; } = string.Empty;
    public string DeliverySlotId { get; set; } = string.Empty;
    public string DeliveryZoneId { get; set; } = string.Empty;
    public OrderStage Stage { get; set; } = OrderStage.Novo;
    /// <summary>O cliente topa receber antes do dia combinado (interruptor do checkout).</summary>
    public bool AllowEarlyDelivery { get; set; }
    /// <summary>O cliente topa que a entrega fique com um vizinho se ele não estiver.</summary>
    public bool NeighborOk { get; set; }
    /// <summary>Quem recebeu de fato: "" (ainda não entregue / o cliente) ou "vizinho".</summary>
    public string ReceivedBy { get; set; } = string.Empty;
    /// <summary>Qual casa ou apto do vizinho (o entregador anota na hora).</summary>
    public string ReceivedWhere { get; set; } = string.Empty;
    public DateTime? AcceptedAtUtc { get; set; }
    public DateTime? RejectedAtUtc { get; set; }
    public string RejectReason { get; set; } = string.Empty;
    public DateTime? SeparatedAtUtc { get; set; }
    public DateTime? OutForDeliveryAtUtc { get; set; }
    /// <summary>Saiu antes do dia prometido.</summary>
    public bool EarlyDispatch { get; set; }
    /// <summary>"", "early", "on_time" ou "late" (data real × prometida, fuso de São Paulo).</summary>
    public string DeliveryTiming { get; set; } = string.Empty;
    /// <summary>Dias de diferença: negativo = antecipada, positivo = atrasada.</summary>
    public int DeliveryDiffDays { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Discount { get; set; }
    public decimal CouponDiscount { get; set; }
    public string? AppliedCouponCode { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }
    public string? Issue { get; set; }
    public string Note { get; set; } = string.Empty;
    public bool IsLiveApp { get; set; }
    public bool ConfirmedByClient { get; set; }
    public bool TimeConfirmed { get; set; }
    /// <summary>"none" (sem cobranca online / pagar na entrega), "pix" ou "card".</summary>
    public string PaymentMethod { get; set; } = "none";
    /// <summary>"none", "pending", "paid", "expired" ou "refunded". Pedido "pending" nao pode ser aceito nem separado.</summary>
    public string PaymentStatus { get; set; } = "none";
    public DateTime? PaidAtUtc { get; set; }
    public DateTime? PaymentExpiresAtUtc { get; set; }
    /// <summary>Código da tentativa gerado no aparelho: reenviar o mesmo não cria outro pedido.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string RequestKey { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public string PaymentProviderId { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public string PixCopyPaste { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public string CheckoutUrl { get; set; } = string.Empty;
    /// <summary>pending_payment, reserved, confirmed, expired, cancelled ou released. Calculado ao salvar.</summary>
    public string ReservationStatus { get; set; } = "reserved";
    /// <summary>Quando a vaga e o estoque voltaram (uma vez só). Nulo = o pedido ainda ocupa a vaga.</summary>
    public DateTime? ReleasedAtUtc { get; set; }
    /// <summary>Tirado da fila da equipe, sem apagar.</summary>
    public DateTime? ArchivedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DeliveredAtUtc { get; set; }

    public List<OrderLineItem> LineItems { get; set; } = [];
    public OrderReview? Review { get; set; }
}

/// <summary>Trilha de auditoria do dinheiro: cada mudanca de status de pagamento fica registrada.</summary>
public sealed class PaymentLog
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string ProviderPaymentId { get; set; } = string.Empty;
    public string Event { get; set; } = string.Empty;   // created, paid, expired, refunded, mismatch, manual_paid, webhook_rejected...
    public decimal Amount { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class OrderLineItem
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool Picked { get; set; }
    /// <summary>Quanto este item tirou do estoque (milésimos), para devolver se o pedido cair.</summary>
    public int StockMilli { get; set; }
    /// <summary>Quanto usou da quantidade limitada do fornecedor, e de qual aviso.</summary>
    public int LimitMilli { get; set; }
    public int LimitSeq { get; set; }
    // o que vai no lugar, depois de autorizado (OrderChange guarda a história). O item comprado acima não muda.
    public string? ChangedProductId { get; set; }
    public string? ChangedName { get; set; }
    public string? ChangedLabel { get; set; }
    public int? ChangedQuantity { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public string NowProductId => ChangedProductId ?? ProductId;
    [System.Text.Json.Serialization.JsonIgnore] public string NowName => ChangedName ?? ProductName;
    [System.Text.Json.Serialization.JsonIgnore] public string NowLabel => ChangedLabel ?? Label;
    [System.Text.Json.Serialization.JsonIgnore] public int NowQuantity => ChangedQuantity ?? Quantity;
}

public sealed class OrderReview
{
    public int Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public int Stars { get; set; } = 5;
    public string TagsCsv { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
