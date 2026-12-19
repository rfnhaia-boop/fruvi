using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fruvi.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFruviInfrastructure(this IServiceCollection services, IConfiguration configuration, string contentRootPath)
    {
        var postgresConn = configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(postgresConn))
        {
            services.AddDbContext<FruviDbContext, PostgresFruviDbContext>(opt => opt.UseNpgsql(postgresConn, npgsql =>
            {
                npgsql.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: TimeSpan.FromSeconds(5),
                    errorCodesToAdd: null);
                npgsql.CommandTimeout(15);
            }));
        }
        else
        {
            var dataDir = configuration["Storage:DataDir"] ?? Path.Combine(contentRootPath, "data");
            Directory.CreateDirectory(dataDir);
            var sqlitePath = Path.Combine(dataDir, "fruvi.db");
            services.AddDbContext<FruviDbContext, SqliteFruviDbContext>(opt => opt.UseSqlite($"Data Source={sqlitePath}"));
        }

        var mediaDir = configuration["Storage:MediaDir"] ?? Path.Combine(contentRootPath, "storage", "media");
        Directory.CreateDirectory(mediaDir);
        services.AddScoped<IMediaStorageService>(sp => new MediaStorageService(sp.GetRequiredService<FruviDbContext>(), mediaDir));

        return services;
    }
}
