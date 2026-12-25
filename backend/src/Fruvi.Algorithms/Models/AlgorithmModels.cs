using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Models;

public sealed record RecommendationContext(
    UserProfile Profile,
    IReadOnlyCollection<Product> Catalog,
    IReadOnlySet<string> FavoriteProductIds,
    IReadOnlyCollection<Order> PastOrders,
    IReadOnlyCollection<UserInteractionEvent> RecentEvents,
    IReadOnlyCollection<string> CartProductIds,
    AlgorithmWeightConfig Weights,
    int Limit = 12,
    string? CategoryFilter = null,
    DateTime? NowUtc = null
);

public sealed record ScoreBreakdown(
    double QuizScore,
    double FavoriteScore,
    double CategoryAffinityScore,
    double PurchaseRecencyScore,
    double TelemetryScore,
    double MarginFreshnessScore
);

public sealed record ProductRecommendation(
    string ProductId,
    string Name,
    string Category,
    decimal Price,
    string Unit,
    string ImgKey,
    double TotalScore,
    string? RecommendedBadge,
    IReadOnlyList<string> Reasons,
    ScoreBreakdown Breakdown
);

public sealed record BulkKgTierResult(
    int WeightKg,
    decimal BasePricePerKg,
    decimal DiscountPct,
    decimal FinalPricePerKg,
    decimal OriginalTotal,
    decimal FinalTotal,
    decimal Savings,
    int? NextTierKg,
    decimal? NextTierDiscountPct,
    int MissingKgForNextTier,
    int ProgressPct
);

public sealed record CartItemInput(
    string ProductId,
    int Quantity,
    decimal UnitPrice,
    string? Variant = null,
    // Menor valor que esta unidade pode custar depois de cupom/desconto (0 = sem trava).
    decimal FloorPrice = 0m,
    // Dados que só o servidor preenche, para saber se o cupom vale para esta linha.
    string? Category = null,
    bool OnPromo = false,
    bool OnBulk = false
);

public sealed record CartEvaluationRequest(
    IReadOnlyCollection<CartItemInput> Items,
    string? CouponCode,
    AppConfigSetting AppConfig,
    IReadOnlyCollection<Coupon> AvailableCoupons,
    // Quantos pedidos o cliente já fez. null = desconhecido (prévia anônima).
    int? CustomerPriorOrders = null,
    // Motivo já conferido no banco para o cupom não valer (limite, data). null = pode.
    string? CouponBlock = null,
    // Quanto a cidade da entrega soma na taxa e no valor da entrega grátis.
    decimal DeliveryFeeExtra = 0m,
    decimal FreeShippingExtra = 0m
);

/// <summary>
/// Preço oficial de uma linha do pedido, calculado no servidor a partir do catálogo
/// (o app só sugere o preço; quem manda é o banco).
/// </summary>
public sealed record LinePriceResult(
    decimal UnitPrice,
    decimal BasePrice,
    decimal PromoPct,
    decimal PortionMultiplier,
    string Label,
    bool LabelRecognized,
    decimal FloorPrice = 0m,
    decimal BulkPct = 0m
);

public sealed record CartEvaluationResult(
    int ItemCount,
    decimal Subtotal,
    decimal MetaMinOrder,
    decimal MissingForFreeShipping,
    int MetaProgressPct,
    bool MetaUnlocked,
    decimal AutoDiscount,
    string? AppliedCouponCode,
    bool CouponValid,
    string? CouponMessage,
    decimal CouponDiscount,
    bool FreeShipping,
    decimal DeliveryFee,
    decimal FinalTotal
);

public sealed record ReplenishmentSuggestion(
    string ProductId,
    string Name,
    decimal Price,
    string ImgKey,
    string Reason,
    string Kind // "restock" | "cross-sell" | "free-shipping-gap"
);
