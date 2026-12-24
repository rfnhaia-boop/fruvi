using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<ProductProfile> ProductProfiles => Set<ProductProfile>();
    public DbSet<CatalogImage> CatalogImages => Set<CatalogImage>();
    public DbSet<ProductImageChange> ProductImageChanges => Set<ProductImageChange>();
    public DbSet<CatalogCategory> CatalogCategories => Set<CatalogCategory>();

    private static void CatalogModel(ModelBuilder model)
    {
        model.Entity<ProductProfile>(e =>
        {
            e.HasKey(x => x.ProductId);
            e.Property(x => x.PackQuantity).HasPrecision(12, 4);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.BaseKey);
        });
        model.Entity<CatalogImage>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.Sha256);
        });
        model.Entity<ProductImageChange>(e => e.HasIndex(x => x.ProductId));
        model.Entity<CatalogCategory>(e => e.HasKey(x => x.Key));
    }

    private void ImageTrail()
    {
        if (ChangeTracker.Entries<ProductImageChange>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("O histórico de fotos não pode ser alterado.");
    }
}
