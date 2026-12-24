using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<CouponUse> CouponUses => Set<CouponUse>();

    private static void CouponModel(ModelBuilder model)
    {
        model.Entity<Coupon>(e => e.Property(x => x.MaxDiscount).HasPrecision(10, 2));
        model.Entity<CouponUse>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => new { x.Code, x.UserId });
            e.Property(x => x.Discount).HasPrecision(10, 2);
        });
    }

    private List<Order> CouponOrders() => ChangeTracker.Entries<Order>()
        .Where(e => e.State is EntityState.Added or EntityState.Modified && !string.IsNullOrEmpty(e.Entity.AppliedCouponCode)).Select(e => e.Entity).ToList();

    /// <summary>Todo caminho que mexe no pedido passa por aqui: pagar, vencer, recusar, cancelar e estornar atualizam o uso na mesma gravação.</summary>
    private async Task CouponTrailAsync(CancellationToken ct)
    {
        foreach (var order in CouponOrders())
        {
            var use = CouponUses.Local.FirstOrDefault(u => u.OrderId == order.Id) ?? await CouponUses.FirstOrDefaultAsync(u => u.OrderId == order.Id, ct);
            if (use is null) CouponUses.Add(use = NewUse(order, await Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == order.AppliedCouponCode, ct)));
            use.Follow(order);
        }
    }

    private void CouponTrail()
    {
        foreach (var order in CouponOrders())
        {
            var use = CouponUses.Local.FirstOrDefault(u => u.OrderId == order.Id) ?? CouponUses.FirstOrDefault(u => u.OrderId == order.Id);
            if (use is null) CouponUses.Add(use = NewUse(order, Coupons.AsNoTracking().FirstOrDefault(c => c.Code == order.AppliedCouponCode)));
            use.Follow(order);
        }
    }

    private static CouponUse NewUse(Order order, Coupon? coupon) => new()
    {
        OrderId = order.Id, Code = order.AppliedCouponCode!, UserId = order.UserId, Discount = order.CouponDiscount,
        ReturnRule = coupon?.ReturnRule ?? "", ReservedAtUtc = order.CreatedAtUtc
    };
}
