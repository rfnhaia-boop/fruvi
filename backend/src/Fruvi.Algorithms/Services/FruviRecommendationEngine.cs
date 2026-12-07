using Fruvi.Algorithms.Models;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;

namespace Fruvi.Algorithms.Services;

public interface IRecommendationEngine
{
    IReadOnlyList<ProductRecommendation> RankProducts(RecommendationContext context);
}

/// <summary>
/// Multi-signal personalization &amp; ranking engine for Fruvi.
/// Combines explicit preferences (Quiz + Gostei), purchase history recency/cadence,
/// real-time interaction telemetry, and business health (margin + seasonal freshness).
/// </summary>
public sealed class FruviRecommendationEngine : IRecommendationEngine
{
    private static readonly Dictionary<string, string[]> QuizBoostMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["doces"] = ["manga-palmer", "banana-prata", "morango-organico", "uva-vitoria", "uva-thompson", "mamao-papaia"],
        ["tropicais"] = ["abacaxi-perola", "manga-palmer", "manga-tommy", "laranja-pera", "maracuja", "coco-verde"],
        ["fitness"] = ["banana-prata", "laranja-pera", "uva-vitoria", "abacaxi-perola", "ovos", "batata-doce-rosada"],
        ["praticas"] = ["uva-vitoria", "maca-gala", "maca-fuji", "banana-prata", "morango-organico", "mexerica-ole"],
        ["hoje"] = ["manga-palmer", "morango-organico", "mamao-papaia", "melancia"],
        ["ideal"] = ["banana-prata", "abacaxi-perola", "pera-park", "kiwi-verde"],
        ["semana"] = ["maca-gala", "maca-fuji", "laranja-pera", "tangerina-murcote", "limao"],
        ["manha"] = ["morango-organico", "manga-palmer", "banana-prata", "mamao-formosa", "melao-tipo-7-9"],
        ["treino"] = ["banana-prata", "laranja-pera", "uva-vitoria", "coco-verde", "ovos"],
        ["noite"] = ["morango-organico", "uva-vitoria", "manga-palmer", "kiwi-verde", "melao-rei"]
    };

    public IReadOnlyList<ProductRecommendation> RankProducts(RecommendationContext context)
    {
        var now = context.NowUtc ?? DateTime.UtcNow;
        var w = context.Weights;

        // 1. Collect quiz boosted product IDs + count how many quiz answers point to each product
        var quizHits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var answer in new[] { context.Profile.QuizEstilo, context.Profile.QuizPonto, context.Profile.QuizMomento })
        {
            if (string.IsNullOrWhiteSpace(answer)) continue;
            if (!QuizBoostMap.TryGetValue(answer, out var ids)) continue;
            foreach (var id in ids)
                quizHits[id] = quizHits.GetValueOrDefault(id) + 1;
        }

        // 2. Build category affinity from favorites and past orders
        var catalogById = context.Catalog.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var categoryCounts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var favId in context.FavoriteProductIds)
        {
            if (catalogById.TryGetValue(favId, out var fp))
                categoryCounts[fp.Category] = categoryCounts.GetValueOrDefault(fp.Category) + 2.0;
        }

        // 3. Purchase recency + replenishment cadence per product
        var purchaseScoreByProd = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var daysSinceLastPurchase = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var ord in context.PastOrders)
        {
            var daysAgo = Math.Max(0.1, (now - ord.CreatedAtUtc).TotalDays);
            // Exponential recency decay with configurable half-life
            var recencyDecay = Math.Pow(0.5, daysAgo / Math.Max(1.0, w.RecencyHalfLifeDays));
            // Weekly replenishment bell curve (peaks around 6-8 days after purchase)
            var restockWave = Math.Exp(-Math.Pow((daysAgo - 7.0) / 4.5, 2));

            foreach (var item in ord.LineItems)
            {
                var combined = (0.55 * recencyDecay) + (0.45 * restockWave);
                purchaseScoreByProd[item.ProductId] = Math.Min(1.5, purchaseScoreByProd.GetValueOrDefault(item.ProductId) + combined);

                if (!daysSinceLastPurchase.TryGetValue(item.ProductId, out var minDays) || daysAgo < minDays)
                    daysSinceLastPurchase[item.ProductId] = daysAgo;

                if (catalogById.TryGetValue(item.ProductId, out var op))
                    categoryCounts[op.Category] = categoryCounts.GetValueOrDefault(op.Category) + (1.0 * recencyDecay);
            }
        }

        var maxCatAffinity = categoryCounts.Values.DefaultIfEmpty(1.0).Max();

        // 4. Interaction telemetry signal (views, cart adds, searches, likes)
        var telemetryByProd = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in context.RecentEvents)
        {
            if (string.IsNullOrWhiteSpace(ev.ProductId)) continue;
            var hoursAgo = Math.Max(0.1, (now - ev.OccurredAtUtc).TotalHours);
            var freshness = Math.Exp(-hoursAgo / 72.0); // 3-day decay
            var baseSignal = ev.EventType switch
            {
                InteractionEventType.Purchase => 1.0,
                InteractionEventType.Favorite => 0.9,
                InteractionEventType.AddToCart => 0.75,
                InteractionEventType.ViewProduct => 0.35,
                InteractionEventType.Search => 0.45,
                InteractionEventType.Unfavorite => -0.5,
                InteractionEventType.RemoveFromCart => -0.25,
                _ => 0.1
            };
            telemetryByProd[ev.ProductId] = Math.Clamp(telemetryByProd.GetValueOrDefault(ev.ProductId) + (baseSignal * freshness), -1.0, 2.0);
        }

        // 5. Score every active product
        var results = new List<ProductRecommendation>(context.Catalog.Count);

        foreach (var prod in context.Catalog)
        {
            if (!prod.Active) continue;
            if (!string.IsNullOrWhiteSpace(context.CategoryFilter)
                && !context.CategoryFilter.Equals("todas", StringComparison.OrdinalIgnoreCase)
                && !prod.Category.Equals(context.CategoryFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var reasons = new List<string>(4);

            // Quiz affinity
            var hits = quizHits.GetValueOrDefault(prod.Id);
            var quizScore = hits > 0 ? Math.Min(1.0, hits / 2.0) * w.QuizAffinityWeight : 0.0;
            if (hits > 0) reasons.Add("Combina com seu perfil do Quiz");

            // Explicit Favorite (Gostei)
            var isFav = context.FavoriteProductIds.Contains(prod.Id);
            var favScore = isFav ? w.FavoriteBoostWeight : 0.0;
            if (isFav) reasons.Add("Está na sua lista Gostei");

            // Category affinity
            var catRaw = categoryCounts.GetValueOrDefault(prod.Category);
            var catScore = catRaw > 0 ? (catRaw / maxCatAffinity) * w.CategoryAffinityWeight : 0.0;

            // Purchase recency / restock signal
            var purchaseRaw = purchaseScoreByProd.GetValueOrDefault(prod.Id);
            var purchaseScore = Math.Min(1.0, purchaseRaw) * w.PurchaseRecencyWeight;
            var isRestockWindow = daysSinceLastPurchase.TryGetValue(prod.Id, out var d) && d is >= 4.0 and <= 14.0;
            if (isRestockWindow) reasons.Add($"Hora de repor (último pedido há {Math.Round(d)} dias)");
            else if (purchaseRaw > 0) reasons.Add("Você já pediu antes");

            // Telemetry engagement
            var telRaw = telemetryByProd.GetValueOrDefault(prod.Id);
            var telemetryScore = Math.Max(0, Math.Min(1.0, telRaw)) * w.TelemetryEngagementWeight;
            if (telRaw >= 0.45) reasons.Add("Interesse recente no app");

            // Margin health & seasonal peak
            var marginNorm = Math.Clamp((double)prod.MarginPct / 50.0, 0.0, 1.0);
            var seasonalBonus = prod.IsSeasonalPeak ? 0.35 : 0.0;
            var marginFreshnessScore = Math.Min(1.0, (marginNorm * 0.65) + seasonalBonus) * w.MarginAndFreshnessWeight;
            if (prod.IsSeasonalPeak) reasons.Add("Safra no auge");

            // Slight de-duplication nudge if item is already in cart so discovery surfaces new items first
            var inCartPenalty = context.CartProductIds.Contains(prod.Id) ? -4.0 : 0.0;

            var total = Math.Round(quizScore + favScore + catScore + purchaseScore + telemetryScore + marginFreshnessScore + inCartPenalty, 2);

            var badge = isRestockWindow
                ? "Hora de repor"
                : isFav
                    ? "Seu favorito"
                    : hits >= 2
                        ? "Feito para você"
                        : prod.IsSeasonalPeak
                            ? "Safra em alta"
                            : null;

            if (reasons.Count == 0) reasons.Add("Seleção fresca da feira de hoje");

            results.Add(new ProductRecommendation(
                prod.Id,
                prod.Name,
                prod.Category,
                prod.Price,
                prod.Unit,
                prod.ImgKey,
                total,
                badge,
                reasons,
                new ScoreBreakdown(
                    Math.Round(quizScore, 2),
                    Math.Round(favScore, 2),
                    Math.Round(catScore, 2),
                    Math.Round(purchaseScore, 2),
                    Math.Round(telemetryScore, 2),
                    Math.Round(marginFreshnessScore, 2)
                )
            ));
        }

        return results
            .OrderByDescending(r => r.TotalScore)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(context.Limit, 1, 100))
            .ToList();
    }
}
