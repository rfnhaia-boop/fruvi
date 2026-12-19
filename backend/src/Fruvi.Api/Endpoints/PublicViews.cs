using Fruvi.Domain.Entities;
using Fruvi.Algorithms.Models;

namespace Fruvi.Api.Endpoints;

/// <summary>O que pode sair para quem não é admin.</summary>
public static class PublicViews
{
    /// <summary>Equipe sem permissão de ver custo: mesmo formato, sem custo, margem e fornecedor. Só para listas lidas sem rastreamento.</summary>
    public static IReadOnlyList<Product> HideCosts(IReadOnlyList<Product> products)
    {
        foreach (var p in products) { p.Cost = 0; p.MarkupPct = 0; p.BoxCost = null; p.Supplier = string.Empty; }
        return products;
    }

    // A nota por critério inclui a margem (dá para calcular o custo a partir dela), e a nota total também a carrega.
    public static object Recommendations(IReadOnlyList<ProductRecommendation> ranked, bool isAdmin) =>
        isAdmin
            ? ranked
            : ranked.Select(r => new { r.ProductId, r.Name, r.Category, r.Price, r.Unit, r.ImgKey, r.RecommendedBadge, r.Reasons }).ToList();
}
