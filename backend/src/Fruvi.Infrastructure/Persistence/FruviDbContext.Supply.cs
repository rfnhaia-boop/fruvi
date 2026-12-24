using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<SupplyCheck> SupplyChecks => Set<SupplyCheck>();
    public DbSet<SupplyRequest> SupplyRequests => Set<SupplyRequest>();
    public DbSet<SupplyRequestItem> SupplyRequestItems => Set<SupplyRequestItem>();
    public DbSet<OrderChange> OrderChanges => Set<OrderChange>();

    private static void SupplyModel(ModelBuilder model)
    {
        model.Entity<Product>().Property(x => x.SupplyMode).HasDefaultValue("");
        model.Entity<Product>().Property(x => x.Availability).HasDefaultValue("");
        model.Entity<Product>().Property(x => x.AvailabilityNote).HasDefaultValue("");
        model.Entity<Product>().Property(x => x.AvailabilityBy).HasDefaultValue("");
        model.Entity<AppConfigSetting>().Property(x => x.SupplyMode).HasDefaultValue("own");
        model.Entity<SupplyCheck>(e =>
        {
            e.HasKey(x => x.Id);
            // uma pendência aberta por produto e tipo, mesmo com duas pessoas aprovando tabelas ao mesmo tempo
            e.HasIndex(x => new { x.ProductId, x.Kind }).IsUnique().HasFilter("\"Status\" = 'open'");
        });
        model.Entity<SupplyRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SupplierId, x.Day, x.Number }).IsUnique();
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.SupplyRequestId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SupplyRequestItem>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.OrderLineItemId); });
        model.Entity<OrderChange>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
            // um item só pode ter uma proposta esperando resposta
            e.HasIndex(x => x.OrderLineItemId).IsUnique().HasFilter("\"Status\" = 'proposed'");
            e.Property(x => x.Version).IsConcurrencyToken();
            foreach (var money in new[] { nameof(OrderChange.FromTotal), nameof(OrderChange.Total), nameof(OrderChange.Refund), nameof(OrderChange.Absorbed) }) e.Property(money).HasPrecision(10, 2);
            e.Property(x => x.FromCost).HasPrecision(12, 4);
            e.Property(x => x.Cost).HasPrecision(12, 4);
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private List<Product> ProductsToStamp() => ChangeTracker.Entries<Product>()
        .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified && e.Property(p => p.SupplyMode).IsModified).Select(e => e.Entity).ToList();

    /// <summary>Produto novo já nasce no modo da loja; quem tem exceção segue a exceção.</summary>
    private async Task SupplyStampAsync(CancellationToken ct)
    {
        if (ProductsToStamp() is not { Count: > 0 } changed) return;
        var general = await AppConfigSettings.AsNoTracking().OrderBy(c => c.Id).Select(c => c.SupplyMode).FirstOrDefaultAsync(ct);
        foreach (var p in changed) p.OnDemand = (p.SupplyMode.Length > 0 ? p.SupplyMode : general) == "on_demand";
    }

    private void SupplyStamp()
    {
        if (ProductsToStamp() is not { Count: > 0 } changed) return;
        var general = AppConfigSettings.AsNoTracking().OrderBy(c => c.Id).Select(c => c.SupplyMode).FirstOrDefault();
        foreach (var p in changed) p.OnDemand = (p.SupplyMode.Length > 0 ? p.SupplyMode : general) == "on_demand";
    }
}
