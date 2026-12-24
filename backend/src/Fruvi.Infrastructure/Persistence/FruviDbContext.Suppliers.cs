using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<SupplierUser> SupplierUsers => Set<SupplierUser>();
    public DbSet<SupplierOrder> SupplierOrders => Set<SupplierOrder>();
    public DbSet<SupplierTrip> SupplierTrips => Set<SupplierTrip>();
    public DbSet<SupplierShortage> SupplierShortages => Set<SupplierShortage>();
    public DbSet<SupplierDevice> SupplierDevices => Set<SupplierDevice>();

    private static void SupplierPortalModel(ModelBuilder model)
    {
        model.Entity<SupplierUser>(e =>
        {
            e.HasKey(x => x.UserId);
            e.HasIndex(x => x.SupplierId);
        });
        model.Entity<SupplierOrder>(e =>
        {
            e.HasKey(x => x.OrderId);
            e.HasIndex(x => x.SupplierId);
            e.HasIndex(x => x.TripId);
            e.Property(x => x.PaidAmount).HasPrecision(12, 2);
            e.HasOne<Order>().WithOne().HasForeignKey<SupplierOrder>(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SupplierTrip>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SupplierId, x.Day, x.Number }).IsUnique();
        });
        model.Entity<SupplierShortage>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderLineItemId).IsUnique();
            e.HasIndex(x => x.OrderId);
            e.Property(x => x.Refund).HasPrecision(10, 2);
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SupplierDevice>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.UserId); });
    }
}
