using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fruvi.Infrastructure.Persistence;

// Cada banco tem o seu conjunto de migrations (os tipos de coluna são diferentes).
public sealed class SqliteFruviDbContext(DbContextOptions<SqliteFruviDbContext> options) : FruviDbContext(options);
public sealed class PostgresFruviDbContext(DbContextOptions<PostgresFruviDbContext> options) : FruviDbContext(options);

public sealed class SqliteDesignFactory : IDesignTimeDbContextFactory<SqliteFruviDbContext>
{
    public SqliteFruviDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite("Data Source=design.db").Options);
}

public sealed class PostgresDesignFactory : IDesignTimeDbContextFactory<PostgresFruviDbContext>
{
    // Só gera arquivos e scripts; não conecta. Para aplicar à mão, passe a conexão em FRUVI_EF_POSTGRES.
    public PostgresFruviDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresFruviDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("FRUVI_EF_POSTGRES") ?? "Host=127.0.0.1;Database=design").Options);
}
