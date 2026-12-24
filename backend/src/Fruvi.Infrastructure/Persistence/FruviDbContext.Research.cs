using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<ResearchRequest> ResearchRequests => Set<ResearchRequest>();
    public DbSet<ResearchItem> ResearchItems => Set<ResearchItem>();
    public DbSet<ResearchImport> ResearchImports => Set<ResearchImport>();
    public DbSet<ResearchFinding> ResearchFindings => Set<ResearchFinding>();
    public DbSet<ResearchTemplate> ResearchTemplates => Set<ResearchTemplate>();
    public DbSet<ResearchSettings> ResearchSettings => Set<ResearchSettings>();

    private static void ResearchModel(ModelBuilder model)
    {
        model.Entity<ResearchRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
        });
        model.Entity<ResearchItem>(e =>
        {
            e.HasIndex(x => new { x.RequestId, x.ProductId }).IsUnique();
            e.HasIndex(x => new { x.RequestId, x.ItemId }).IsUnique();
            e.HasOne<ResearchRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ResearchImport>(e =>
        {
            e.HasIndex(x => x.Sha256).IsUnique();
            e.HasIndex(x => new { x.RequestId, x.ResultId }).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasOne<ResearchRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ResearchFinding>(e =>
        {
            foreach (var name in new[] { nameof(ResearchFinding.NormalPrice), nameof(ResearchFinding.PromoPrice), nameof(ResearchFinding.PricePerUnit) })
                e.Property(name).HasPrecision(12, 2);
            e.Property(x => x.Quantity).HasPrecision(12, 4);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.RequestId, x.Fingerprint }).IsUnique();
            e.HasIndex(x => x.MarketReferenceId);
            e.HasIndex(x => x.ProductId);
            e.HasOne<ResearchImport>().WithMany().HasForeignKey(x => x.ImportId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ResearchTemplate>(e => e.HasKey(x => x.Id));
        model.Entity<ResearchSettings>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.LowRatio).HasPrecision(6, 3);
            e.Property(x => x.HighRatio).HasPrecision(6, 3);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
    }

    /// <summary>O histórico da pesquisa só cresce: nada é apagado e o que chegou no arquivo não muda.</summary>
    private void ResearchTrail()
    {
        foreach (var e in ChangeTracker.Entries())
        {
            if (e.State == EntityState.Deleted && e.Entity is (ResearchRequest or ResearchItem or ResearchImport or ResearchFinding))
                throw new InvalidOperationException("O histórico de pesquisas não é apagado: cancele o pedido.");
            if (e.State != EntityState.Modified) continue;
            string[] frozen = e.Entity switch
            {
                ResearchFinding => [nameof(ResearchFinding.OriginalJson), nameof(ResearchFinding.Fingerprint)],
                ResearchImport => [nameof(ResearchImport.Payload), nameof(ResearchImport.Sha256), nameof(ResearchImport.SentById)],
                _ => []
            };
            if (frozen.Any(name => !Equals(e.Property(name).OriginalValue, e.Property(name).CurrentValue)))
                throw new InvalidOperationException("O resultado recebido não pode ser alterado.");
        }
    }
}
