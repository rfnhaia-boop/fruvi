namespace Fruvi.Domain.Entities;

/// <summary>
/// M2 — evento de comportamento v2 (coleta para aprendizado). Só é gravado com consentimento do visitante.
/// SessionId é um identificador aleatório do aparelho (sem dado pessoal); UserId só existe se a pessoa estiver logada.
/// Cada recomendação exibida guarda onde apareceu, em que posição e qual algoritmo/versão/variante a gerou,
/// para que depois se possa medir o que realmente funcionou (CTR, adição ao carrinho, compra).
/// </summary>
public sealed class ShopEvent
{
    public long Id { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? ProductId { get; set; }
    /// <summary>Produto "de origem" da sugestão (ex.: quem leva X leva Y → X). </summary>
    public string? SourceProductId { get; set; }
    public string? Surface { get; set; }
    public int? Position { get; set; }
    public string? AlgorithmId { get; set; }
    public string? AlgorithmVersion { get; set; }
    /// <summary>shadow | control | suggest | auto — preenchido pelo algoritmo, nunca inventado pelo app.</summary>
    public string? Variant { get; set; }
    public string? Query { get; set; }
    public int? ResultCount { get; set; }
    public decimal? Value { get; set; }
    public int? Quantity { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
}

public static class ShopEventRules
{
    public static readonly HashSet<string> ClientTypes = new(StringComparer.Ordinal)
    {
        "view_product", "impression", "click", "add_to_cart", "remove_from_cart",
        "search", "search_no_result", "stockout_seen", "checkout_start"
    };
    /// <summary>Gravados só pelo servidor (não dá para forjar).</summary>
    public const string Purchase = "purchase";

    public static readonly HashSet<string> Surfaces = new(StringComparer.Ordinal)
    {
        "home", "category", "product", "cart", "checkout", "search", "complete_order", "favorites", "reorder"
    };
    public static readonly HashSet<string> Variants = new(StringComparer.Ordinal) { "shadow", "control", "suggest", "auto", "rule" };
}
