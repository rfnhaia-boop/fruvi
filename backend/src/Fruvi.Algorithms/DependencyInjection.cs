using Fruvi.Algorithms.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Fruvi.Algorithms;

public static class DependencyInjection
{
    public static IServiceCollection AddFruviAlgorithms(this IServiceCollection services)
    {
        services.AddSingleton<IRecommendationEngine, FruviRecommendationEngine>();
        services.AddSingleton<IPricingEngine, FruviPricingEngine>();
        services.AddSingleton<IReplenishmentEngine, FruviReplenishmentEngine>();
        return services;
    }
}
