using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>
/// Banco vazio e atualizado para cada teste. As migrações de verdade rodam uma vez por execução, num banco modelo;
/// cada teste recebe uma cópia dele. Os testes que conferem as próprias migrações continuam rodando passo a passo.
/// </summary>
internal static class TestDb
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly string Id = Guid.NewGuid().ToString("N");
    private static string? _file, _template;

    public static async Task PrepareAsync(FruviDbContext db)
    {
        await Gate.WaitAsync();
        try
        {
            if (db.Database.IsSqlite()) await SqliteAsync(new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource);
            else await PostgresAsync(db.Database.GetConnectionString()!);
        }
        finally { Gate.Release(); }
        await db.Database.MigrateAsync(); // confere que não sobrou nada pendente
    }

    private static async Task SqliteAsync(string target)
    {
        if (File.Exists(target)) return;
        if (_file is null)
        {
            var file = Path.Combine(Path.GetTempPath(), $"fruvi-modelo-{Id}.db");
            await using (var model = new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options))
            {
                await model.Database.MigrateAsync();
                await model.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)");
            }
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { File.Delete(file); } catch (IOException) { } };
            _file = file;
        }
        File.Copy(_file, target);
    }

    private static async Task PostgresAsync(string connection)
    {
        var target = new NpgsqlConnectionStringBuilder(connection);
        var name = target.Database!;
        var server = new NpgsqlConnectionStringBuilder(connection) { Database = "postgres", Pooling = false }.ToString();
        if (_template is null)
        {
            var template = $"modelo_{Id}";
            var own = new NpgsqlConnectionStringBuilder(connection) { Database = template, Pooling = false }.ToString();
            await using (var model = new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(own).Options)) await model.Database.MigrateAsync();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Run(server, $"DROP DATABASE IF EXISTS \"{template}\"").Wait(5000); } catch (AggregateException) { } };
            _template = template;
        }
        await Run(server, $"CREATE DATABASE \"{name}\" TEMPLATE \"{_template}\"");
    }

    private static async Task Run(string connection, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync();
        await using var command = new NpgsqlCommand(sql, open);
        await command.ExecuteNonQueryAsync();
    }
}
