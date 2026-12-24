using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierTerm> SupplierTerms => Set<SupplierTerm>();
    public DbSet<SupplierItem> SupplierItems => Set<SupplierItem>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceListFile> PriceListFiles => Set<PriceListFile>();
    public DbSet<PriceListLine> PriceListLines => Set<PriceListLine>();
    public DbSet<ProductCostHistory> ProductCostHistory => Set<ProductCostHistory>();
    public DbSet<PlannedPurchase> PlannedPurchases => Set<PlannedPurchase>();
    public DbSet<CommercialPolicy> CommercialPolicies => Set<CommercialPolicy>();

    /// <summary>A aprovação de tabela grava o próprio histórico; aí o registro automático fica desligado.</summary>
    public bool CostHistoryHandled { get; set; }

    private static void PurchasingModel(ModelBuilder model)
    {
        model.Entity<Supplier>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.MinOrder).HasPrecision(12, 2);
            e.Property(x => x.DefaultDiscountPct).HasPrecision(6, 2);
            e.Property(x => x.DeliveryCost).HasPrecision(12, 2);
            e.Property(x => x.SeparationCost).HasPrecision(12, 2);
        });
        model.Entity<SupplierTerm>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SupplierId);
            e.Property(x => x.DiscountPct).HasPrecision(6, 2);
            e.Property(x => x.MinOrder).HasPrecision(12, 2);
            e.Property(x => x.DeliveryCost).HasPrecision(12, 2);
            e.Property(x => x.SeparationCost).HasPrecision(12, 2);
        });
        model.Entity<SupplierItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SupplierId, x.Key }).IsUnique();
            e.HasIndex(x => x.ProductId);
            e.Property(x => x.Content).HasPrecision(12, 4);
            e.Property(x => x.Factor).HasPrecision(12, 4);
            e.Property(x => x.BoxContent).HasPrecision(12, 4);
            e.Property(x => x.DiscountPct).HasPrecision(6, 2);
        });
        model.Entity<PriceList>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SupplierId, x.Hash });
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        model.Entity<PriceListFile>(e =>
        {
            e.HasKey(x => x.PriceListId);
            e.Property(x => x.PriceListId).ValueGeneratedNever();
        });
        model.Entity<PriceListLine>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PriceListId);
            e.HasIndex(x => x.ProductId);
            foreach (var name in new[] { nameof(PriceListLine.Factor), nameof(PriceListLine.Price), nameof(PriceListLine.Content), nameof(PriceListLine.BoxPrice), nameof(PriceListLine.BoxContent), nameof(PriceListLine.AppliedCost), nameof(PriceListLine.PreviousCost), nameof(PriceListLine.PreviousBoxCost) })
                e.Property(name).HasPrecision(12, 4);
            e.Property(x => x.DiscountPct).HasPrecision(6, 2);
        });
        model.Entity<ProductCostHistory>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProductId, x.Date });
            e.Property(x => x.ListPrice).HasPrecision(12, 4);
            e.Property(x => x.DiscountPct).HasPrecision(6, 2);
            e.Property(x => x.Cost).HasPrecision(12, 4);
        });
        model.Entity<PlannedPurchase>(e =>
        {
            e.HasKey(x => x.Id);
            foreach (var name in new[] { nameof(PlannedPurchase.Demand), nameof(PlannedPurchase.BoxContent), nameof(PlannedPurchase.LooseQty), nameof(PlannedPurchase.Estimated), nameof(PlannedPurchase.PaidTotal), nameof(PlannedPurchase.BoughtQty) })
                e.Property(name).HasPrecision(12, 4);
        });
        model.Entity<CommercialPolicy>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.SurchargeOnListPct).HasPrecision(7, 2);
            e.Property(x => x.FloorMarkupPct).HasPrecision(7, 2);
            e.Property(x => x.PaymentFeePct).HasPrecision(7, 2);
            e.Property(x => x.OtherCostPerUnit).HasPrecision(12, 4);
        });
    }

    /// <summary>Todo custo de produto que mudar por fora da aprovação de tabela entra no histórico.</summary>
    private void CostTrail()
    {
        if (ChangeTracker.Entries<ProductCostHistory>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("O histórico de custos não pode ser alterado.");
        // sem pessoa identificada é carga inicial ou rotina do sistema
        if (CostHistoryHandled || ActorId.Length == 0) return;
        foreach (var e in ChangeTracker.Entries<Product>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var cost = e.Property(p => p.Cost);
            if (cost.CurrentValue <= 0 || (e.State == EntityState.Modified && cost.OriginalValue == cost.CurrentValue)) continue;
            ProductCostHistory.Add(new ProductCostHistory
            {
                ProductId = e.Entity.Id, Kind = "manual", Cost = cost.CurrentValue, Date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)),
                By = Actor, Reason = ChangeReason
            });
        }
    }
}
