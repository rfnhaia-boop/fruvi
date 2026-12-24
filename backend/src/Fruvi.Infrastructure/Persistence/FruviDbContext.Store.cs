using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<Storefront> Storefronts => Set<Storefront>();
    public DbSet<DeliveryCalendar> DeliveryCalendars => Set<DeliveryCalendar>();
    public DbSet<DeliveryException> DeliveryExceptions => Set<DeliveryException>();

    private static void StoreModel(ModelBuilder model)
    {
        model.Entity<Storefront>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        model.Entity<DeliveryCalendar>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        model.Entity<DeliveryException>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Date).IsUnique();
            e.Property(x => x.Version).IsConcurrencyToken();
        });
    }
}
