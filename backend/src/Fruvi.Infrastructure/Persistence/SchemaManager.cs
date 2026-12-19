using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace Fruvi.Infrastructure.Persistence;

/// <summary>Deixa o banco no esquema desta versão, preservando os registros.</summary>
public static class SchemaManager
{
    public static bool IsPostgres(FruviDbContext db) => db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Devolve se as três colunas que pedem ajuste de dados já existiam antes.</summary>
    public static async Task<(bool FirstOrderOnly, bool PromoFirstOnly, bool AllowEarly)> PrepareAsync(FruviDbContext db, ILogger? log, CancellationToken ct)
    {
        // contexto sem migrations (testes em memória): cria direto do modelo
        if (!db.Database.GetMigrations().Any())
        {
            await db.Database.EnsureCreatedAsync(ct);
            return (true, true, true);
        }

        var isPg = IsPostgres(db);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var flags = (true, true, true);
            var applied = await db.Database.GetAppliedMigrationsAsync(ct);
            if (!applied.Any() && await TableExistsAsync(db, "Products", isPg, ct))
            {
                log?.LogWarning("Banco anterior às migrations: atualizando e marcando a linha de base.");
                flags = (await FruviDataSeeder.ColumnExistsAsync(db, "Coupons", "FirstOrderOnly", isPg, ct),
                         await FruviDataSeeder.ColumnExistsAsync(db, "Campaigns", "FirstOrderOnly", isPg, ct),
                         await FruviDataSeeder.ColumnExistsAsync(db, "Orders", "AllowEarlyDelivery", isPg, ct));
                await LegacySchema.UpgradeAsync(db, isPg, log, ct);
                var history = db.GetService<IHistoryRepository>();
                await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), ct);
                await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(db.Database.GetMigrations().First(), ProductInfo.GetVersion())), ct);
            }
            await db.Database.MigrateAsync(ct);
            await EnsureUniqueEmailAsync(db, log, ct);
            await VerifyAsync(db, ct);
            return flags;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// E-mail único sem diferenciar maiúsculas. O índice é sobre uma expressão, que o modelo não descreve,
    /// então vale para banco novo e antigo por aqui. Com contas já repetidas, avisa e segue.
    /// </summary>
    private static async Task EnsureUniqueEmailAsync(FruviDbContext db, ILogger? log, CancellationToken ct)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_UserProfiles_GoogleSub" ON "UserProfiles" ("GoogleSub");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "UX_UserProfiles_EmailLower" ON "UserProfiles" (lower("Email"));""", ct);
        }
        catch (System.Data.Common.DbException ex)
        {
            log?.LogWarning(ex, "Não foi possível criar o índice único de e-mail (há contas repetidas?).");
        }
    }

    /// <summary>
    /// Uma instância por vez na subida inteira (migrations, dados iniciais e adoção da equipe).
    /// No SQLite não há o que travar: roda uma instância só.
    /// </summary>
    public static async Task<IAsyncDisposable> StartupLockAsync(FruviDbContext db, CancellationToken ct)
    {
        if (!IsPostgres(db)) return new Release(null);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(hashtext('fruvi-startup'))", ct);
        return new Release(db);
    }

    private sealed class Release(FruviDbContext? db) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (db is null) return;
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(hashtext('fruvi-startup'))");
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(FruviDbContext db, string table, bool isPg, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = isPg
            ? $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = '{table}'"
            : $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    /// <summary>Todas as tabelas e colunas do modelo precisam existir; senão é melhor não subir.</summary>
    public static async Task VerifyAsync(FruviDbContext db, CancellationToken ct)
    {
        var missing = new List<string>();
        foreach (var type in db.Model.GetEntityTypes())
        {
            if (type.GetTableName() is not { } table) continue;
            var columns = string.Join(", ", type.GetProperties().Select(p => $"\"{p.GetColumnName()}\""));
            try
            {
                await using var cmd = db.Database.GetDbConnection().CreateCommand();
                cmd.CommandText = $"SELECT {columns} FROM \"{table}\" WHERE 1 = 0";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (System.Data.Common.DbException ex) { missing.Add($"{table}: {ex.Message}"); }
        }
        if (missing.Count > 0) throw new InvalidOperationException("Esquema do banco incompleto. " + string.Join(" | ", missing));
    }
}
