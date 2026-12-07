using Fruvi.Algorithms.Models;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Services;

public interface IReplenishmentEngine
{
    IReadOnlyList<ReplenishmentSuggestion> SuggestForCartAndHistory(
        IReadOnlyCollection<Product> catalog,
        IReadOnlyCollection<string> cartProductIds,
        IReadOnlySet<string> favoriteIds,
        IReadOnlyCollection<Order> pastOrders,
        decimal missingForFreeShipping,
        int limit = 6,
        DateTime? nowUtc = null);
}

/// <summary>
/// Cross-sell, culinary pairing, free-shipping gap filler, and restock cadence predictor.
/// Powers "Mais da feira", "Complete para frete grátis", and smart restock nudges.
/// </summary>
public sealed class FruviReplenishmentEngine : IReplenishmentEngine
{
    private static readonly Dictionary<string, string[]> CulinaryPairings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["folhas"] = ["tomate-cereja", "tomate-salada-graudo", "limao", "pepino-japones", "cenoura"],
        ["legumes"] = ["cheiro-verde", "alho", "cebola-roxa", "tomate-salada-graudo", "pimentao-colorido"],
        ["frutas"] = ["morango-organico", "banana-prata", "uva-thompson", "kiwi-verde", "manga-tommy"],
        ["tropicais"] = ["limao", "maracuja", "abacaxi-perola", "coco-verde", "mamao-papaia"],
        ["citricas"] = ["gengibre", "couve-manteiga", "maca-fuji", "pepino-comum"],
        ["raizes"] = ["cheiro-verde", "couve-manteiga", "manjericao", "ovos"],
        ["temperos"] = ["tomate-cereja", "mandioca-descascada", "alface-crespa", "limao"]
    };

    public IReadOnlyList<ReplenishmentSuggestion> SuggestForCartAndHistory(
        IReadOnlyCollection<Product> catalog,
        IReadOnlyCollection<string> cartProductIds,
        IReadOnlySet<string> favoriteIds,
        IReadOnlyCollection<Order> pastOrders,
        decimal missingForFreeShipping,
        int limit = 6,
        DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var inCart = new HashSet<string>(cartProductIds, StringComparer.OrdinalIgnoreCase);
        var activeById = catalog.Where(p => p.Active).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var suggestions = new List<ReplenishmentSuggestion>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(Product p, string reason, string kind)
        {
            if (inCart.Contains(p.Id) || !added.Add(p.Id)) return;
            suggestions.Add(new ReplenishmentSuggestion(p.Id, p.Name, p.Price, p.ImgKey, reason, kind));
        }

        // 1. Free-shipping gap optimizer: pick an item priced right around the missing gap
        if (missingForFreeShipping is > 0m and <= 65m)
        {
            var gapMatch = catalog
                .Where(p => p.Active && !inCart.Contains(p.Id) && p.Price >= missingForFreeShipping * 0.85m && p.Price <= missingForFreeShipping + 18m)
                .OrderByDescending(p => favoriteIds.Contains(p.Id))
                .ThenBy(p => Math.Abs(p.Price - missingForFreeShipping))
                .FirstOrDefault();

            if (gapMatch is not null)
                TryAdd(gapMatch, $"Completa o frete grátis faltando R$ {missingForFreeShipping:0.00}", "free-shipping-gap");
        }

        // 2. Smart restock cadence (items bought 5-14 days ago)
        foreach (var ord in pastOrders.OrderByDescending(o => o.CreatedAtUtc))
        {
            var daysAgo = (now - ord.CreatedAtUtc).TotalDays;
            if (daysAgo is < 4.0 or > 18.0) continue;

            foreach (var it in ord.LineItems)
            {
                if (activeById.TryGetValue(it.ProductId, out var prod))
                    TryAdd(prod, $"Você pediu há {Math.Round(daysAgo)} dias · Hora de repor", "restock");
                if (suggestions.Count >= limit) return suggestions;
            }
        }

        // 3. Culinary pairing cross-sell based on items currently in the cart
        foreach (var cid in cartProductIds)
        {
            if (!activeById.TryGetValue(cid, out var cartProd)) continue;
            if (!CulinaryPairings.TryGetValue(cartProd.Category, out var pairIds)) continue;

            foreach (var pid in pairIds)
            {
                if (activeById.TryGetValue(pid, out var pairProd))
                    TryAdd(pairProd, $"Combina muito bem com {cartProd.Name}", "cross-sell");
                if (suggestions.Count >= limit) return suggestions;
            }
        }

        // 4. Fill remaining slots with customer favorites & seasonal staples
        foreach (var favId in favoriteIds)
        {
            if (activeById.TryGetValue(favId, out var favProd))
                TryAdd(favProd, "Um dos seus favoritos em Gostei", "cross-sell");
            if (suggestions.Count >= limit) return suggestions;
        }

        foreach (var prod in catalog.Where(p => p.Active).OrderByDescending(p => p.IsSeasonalPeak).ThenBy(p => p.Price))
        {
            TryAdd(prod, "Destaque fresco da feira de hoje", "cross-sell");
            if (suggestions.Count >= limit) break;
        }

        return suggestions;
    }
}
