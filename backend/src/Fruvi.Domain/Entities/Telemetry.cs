using Fruvi.Domain.Enums;

namespace Fruvi.Domain.Entities;

/// <summary>
/// Captures user behavior signals (views, cart adds, favorites, searches, purchases)
/// that continuously feed the Fruvi Recommendation & Replenishment algorithms.
/// </summary>
public sealed class UserInteractionEvent
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? ProductId { get; set; }
    public InteractionEventType EventType { get; set; }
    public string? QueryOrContext { get; set; }
    public decimal? NumericWeight { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Live tunable weights for the Fruvi Recommendation Algorithm.
/// Persisted in DB so operators can experiment and tune ranking behavior from the Desk.
/// </summary>
public sealed class AlgorithmWeightConfig
{
    public int Id { get; set; } = 1;
    public double QuizAffinityWeight { get; set; } = 32.0;
    public double FavoriteBoostWeight { get; set; } = 28.0;
    public double CategoryAffinityWeight { get; set; } = 16.0;
    public double PurchaseRecencyWeight { get; set; } = 24.0;
    public double TelemetryEngagementWeight { get; set; } = 14.0;
    public double MarginAndFreshnessWeight { get; set; } = 10.0;
    public double RecencyHalfLifeDays { get; set; } = 14.0;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
