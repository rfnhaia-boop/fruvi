using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<PricingRule> PricingRules => Set<PricingRule>();
    public DbSet<MarketReference> MarketReferences => Set<MarketReference>();
    public DbSet<PriceRecommendation> PriceRecommendations => Set<PriceRecommendation>();
    public DbSet<PriceHistoryEntry> PriceHistory => Set<PriceHistoryEntry>();

    /// <summary>De onde veio a mudança de preço que está sendo gravada.</summary>
    public string PriceOrigin { get; set; } = "manual";

    private static void PricingModel(ModelBuilder model)
    {
        model.Entity<Product>().Ignore(p => p.ProtectedFloor);
        model.Entity<PricingRule>(e =>
        {
            e.Property(x => x.SurchargePct).HasPrecision(7, 2);
            e.Property(x => x.MinContributionMarginPct).HasPrecision(7, 2);
            e.HasIndex(x => new { x.Scope, x.ScopeKey });
        });
        model.Entity<MarketReference>(e =>
        {
            e.Property(x => x.Quantity).HasPrecision(12, 4);
            e.Property(x => x.NormalPrice).HasPrecision(12, 2);
            e.Property(x => x.PromoPrice).HasPrecision(12, 2);
            e.HasIndex(x => x.ProductId);
        });
        model.Entity<PriceRecommendation>(e =>
        {
            foreach (var name in new[] { nameof(PriceRecommendation.CurrentPrice), nameof(PriceRecommendation.ProposedPrice), nameof(PriceRecommendation.MinimumPrice),
                nameof(PriceRecommendation.PreviousPrice), nameof(PriceRecommendation.AppliedPrice) })
                e.Property(name).HasPrecision(12, 2);
            e.Property(x => x.MarginBeforePct).HasPrecision(9, 2);
            e.Property(x => x.MarginAfterPct).HasPrecision(9, 2);
            e.Property(x => x.Status).IsConcurrencyToken();
            e.HasIndex(x => new { x.Status, x.ProductId });
        });
        model.Entity<PriceHistoryEntry>(e =>
        {
            e.Property(x => x.PreviousPrice).HasPrecision(12, 2);
            e.Property(x => x.NewPrice).HasPrecision(12, 2);
            e.Property(x => x.Cost).HasPrecision(12, 4);
            e.HasIndex(x => x.ProductId);
        });
    }

    /// <summary>
    /// Trava de 20%: preço ou custo gravado, por qualquer tela, nunca deixa menos que isso para a Fruvi.
    /// Se o custo subiu e o preço ficou curto, o preço sobe junto até o mínimo.
    /// </summary>
    private void PriceLock()
    {
        foreach (var e in ChangeTracker.Entries<Product>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var p = e.Entity;
            if (e.State == EntityState.Modified && !e.Property(x => x.Price).IsModified && !e.Property(x => x.Cost).IsModified) continue;
            var lowest = Product.LowestPrice(p.Cost);
            if (p.Price <= 0m || p.Price >= lowest) continue;
            p.Price = lowest;
            p.MarkupPct = Math.Round((lowest / p.Cost - 1m) * 100m, 2, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Toda mudança de preço publicado fica registrada, venha de qual tela vier.</summary>
    private void PriceTrail()
    {
        if (ChangeTracker.Entries<PriceHistoryEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("O histórico de preços não pode ser alterado.");
        if (ActorId.Length == 0) return;
        foreach (var e in ChangeTracker.Entries<Product>().Where(e => e.State == EntityState.Modified).ToList())
        {
            var price = e.Property(p => p.Price);
            if (price.OriginalValue == price.CurrentValue) continue;
            PriceHistory.Add(new PriceHistoryEntry
            {
                ProductId = e.Entity.Id, PreviousPrice = price.OriginalValue, NewPrice = price.CurrentValue,
                Cost = e.Entity.Cost, By = Actor, Reason = ChangeReason, Origin = PriceOrigin
            });
        }
    }
}
