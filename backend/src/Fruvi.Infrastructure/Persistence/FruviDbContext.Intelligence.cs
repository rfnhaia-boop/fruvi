using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<RadarDecision> RadarDecisions => Set<RadarDecision>();

    private static void IntelligenceModel(ModelBuilder model)
    {
        model.Entity<RadarDecision>(e =>
        {
            e.HasKey(x => x.Id);
            // decisão só cresce: a que vale é a mais nova de cada chave
            e.HasIndex(x => new { x.Key, x.Id });
            e.HasIndex(x => x.UntilUtc);
        });
    }
}
