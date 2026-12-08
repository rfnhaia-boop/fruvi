namespace Fruvi.Domain.Entities;

public sealed class Product
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = "frutas";
    public string Name { get; set; } = string.Empty;
    public string ImgKey { get; set; } = string.Empty;
    public string? CustomImageUrl { get; set; }
    public string Unit { get; set; } = "1 kg";
    public string SaleMode { get; set; } = "kg"; // "kg" | "un"
    public decimal Cost { get; set; }
    public decimal MarkupPct { get; set; } = 70m;
    public decimal? BoxCost { get; set; }
    public string Supplier { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Badge { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public int Stock { get; set; } = 24;
    /// <summary>A equipe informou quanto tem: baixa a cada venda e some da loja no zero.</summary>
    public bool TrackStock { get; set; }
    /// <summary>Quanto sobra, em milésimos (gramas para quem vende por kg).</summary>
    public int StockMilli { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsSeasonalPeak { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public decimal UnitProfit => Math.Round(Price - Cost, 2);
    public decimal MarginPct => Price > 0 ? Math.Round(((Price - Cost) / Price) * 100m, 1) : 0m;
}
