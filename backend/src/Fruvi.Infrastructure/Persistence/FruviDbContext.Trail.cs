using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<OrderHistory> OrderHistories => Set<OrderHistory>();
    public DbSet<FinancialIssue> FinancialIssues => Set<FinancialIssue>();

    /// <summary>Quem está fazendo a mudança (preenchido por requisição; fora dela é o próprio sistema).</summary>
    public string Actor { get; set; } = "sistema";
    public string ChangeReason { get => _changeReason; set => _changeReason = Redact.Text(value); }
    private string _changeReason = string.Empty;
    /// <summary>Só a limpeza de ambiente de desenvolvimento liga isto.</summary>
    public bool AllowOrderDeletion { get; set; }

    private static readonly string[] Tracked =
        [nameof(Order.Stage), nameof(Order.PaymentStatus), nameof(Order.PaymentMethod), nameof(Order.ReservationStatus), nameof(Order.ArchivedAtUtc), nameof(Order.DeliveryWindow), nameof(Order.Total)];

    public static string ReservationOf(Order o) =>
        o.PaymentStatus == "expired" ? "expired"
        : o.Stage == OrderStage.Recusado ? "cancelled"
        : o.PaymentStatus == "refunded" && o.ReleasedAtUtc != null ? "released"
        : o.PaymentStatus == "pending" ? "pending_payment"
        : o.PaymentStatus == "paid" || o.Stage >= OrderStage.Agendado ? "confirmed"
        : "reserved";

    private void Trail()
    {
        if (!AllowOrderDeletion && ChangeTracker.Entries().Any(e => e.State == EntityState.Deleted
                && e.Entity is Order or OrderLineItem or PaymentLog or OrderHistory or FinancialIssue or FinancialAdjustment
                    or OrderFinancialSnapshot or OrderCostEntry or PaymentFinancialRecord or ReturnDetail or Expense or ExpenseRevision or FinancialEvent or CouponUse or OrderChange))
            throw new InvalidOperationException("Registros comerciais não são apagados: cancele ou arquive o pedido.");

        if (ChangeTracker.Entries<FinancialEvent>().Any(e => e.State == EntityState.Modified))
            throw new InvalidOperationException("Fato financeiro não se altera: registre outro.");

        foreach (var e in ChangeTracker.Entries<Order>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var order = e.Entity;
            order.ReservationStatus = ReservationOf(order);
            var detail = e.State == EntityState.Added
                ? $"{order.ReservationStatus} · R$ {order.Total}"
                : string.Join("; ", Tracked.Select(n => e.Property(n))
                    .Where(p => !Equals(p.OriginalValue, p.CurrentValue))
                    .Select(p => $"{p.Metadata.Name}: {Show(p.OriginalValue)} → {Show(p.CurrentValue)}"));
            if (detail.Length == 0) continue;
            OrderHistories.Add(new OrderHistory
            {
                OrderId = order.Id, Actor = Actor, Action = e.State == EntityState.Added ? "criado" : "alterado",
                Detail = detail, Reason = ChangeReason, AtUtc = DateTime.UtcNow
            });
        }
        static string Show(object? v) => v is null ? "-" : v.ToString()!;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PlainText();
        CouponTrail();
        SupplyStamp();
        Trail();
        CostTrail();
        PriceLock();
        PriceTrail();
        ImageTrail();
        ResearchTrail();
        Audit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PlainText();
        await CouponTrailAsync(cancellationToken);
        await SupplyStampAsync(cancellationToken);
        Trail();
        CostTrail();
        PriceLock();
        PriceTrail();
        ImageTrail();
        ResearchTrail();
        Audit();
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
}
