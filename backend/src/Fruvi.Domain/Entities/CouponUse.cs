using Fruvi.Domain.Enums;

namespace Fruvi.Domain.Entities;

/// <summary>Um uso de cupom por pedido. O estado acompanha o pedido sozinho; a linha nunca é apagada.</summary>
public sealed class CouponUse
{
    public long Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    /// <summary>reserved, consumed, released (não chegou a valer) ou cancelled (valeu e o pedido foi desfeito).</summary>
    public string State { get; set; } = "reserved";
    /// <summary>Se este uso ocupa o limite do cupom.</summary>
    public bool Counts { get; set; } = true;
    public decimal Discount { get; set; }
    /// <summary>Regra de devolução que valia quando o pedido foi feito.</summary>
    public string ReturnRule { get; set; } = string.Empty;
    public DateTime ReservedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ConsumedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>Segue o pedido. Rodar de novo com o mesmo pedido não muda nada.</summary>
    public void Follow(Order o)
    {
        var refunded = o.PaymentStatus == "refunded";
        var undone = o.Stage == OrderStage.Recusado || o.PaymentStatus is "expired" or "cancelled" || refunded && o.ReleasedAtUtc is not null;
        var (state, counts) = undone ? State is "consumed" or "cancelled" ? ("cancelled", ReturnRule == Coupon.ReturnNever) : ("released", false)
            : refunded ? ("cancelled", ReturnRule != Coupon.ReturnOnRefund)
            : o.PaymentStatus == "paid" || o.Stage >= OrderStage.Agendado ? ("consumed", true)
            : ("reserved", true);
        if (state == State && counts == Counts) return;
        (State, Counts) = (state, counts);
        if (state == "consumed") ConsumedAtUtc ??= DateTime.UtcNow;
        ClosedAtUtc = state is "released" or "cancelled" ? DateTime.UtcNow : null;
    }
}
