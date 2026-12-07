using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;

namespace Fruvi.Tests;

public class RecommendationEngineTests
{
    private static List<Product> Catalog() =>
    [
        new() { Id = "manga-palmer", Name = "Manga", Category = "frutas", Price = 10, Cost = 5, Active = true },
        new() { Id = "alface-crespa", Name = "Alface", Category = "folhas", Price = 4, Cost = 2, Active = true },
        new() { Id = "limao", Name = "Limão", Category = "citricas", Price = 6, Cost = 3, Active = true },
        new() { Id = "inativo", Name = "Inativo", Category = "frutas", Price = 6, Cost = 3, Active = false }
    ];

    private static RecommendationContext Ctx(
        UserProfile? profile = null,
        IEnumerable<string>? favs = null,
        IReadOnlyCollection<Order>? orders = null,
        DateTime? now = null) =>
        new(profile ?? new UserProfile(), Catalog(), new HashSet<string>(favs ?? [], StringComparer.OrdinalIgnoreCase),
            orders ?? [], [], [], new AlgorithmWeightConfig(), 10, null, now);

    [Fact]
    public void Inactive_products_are_never_recommended()
    {
        var r = new FruviRecommendationEngine().RankProducts(Ctx());
        Assert.DoesNotContain(r, x => x.ProductId == "inativo");
    }

    [Fact]
    public void Favorite_ranks_first_for_empty_profile()
    {
        var r = new FruviRecommendationEngine().RankProducts(Ctx(favs: ["alface-crespa"]));
        Assert.Equal("alface-crespa", r[0].ProductId);
        Assert.Equal("Seu favorito", r[0].RecommendedBadge);
    }

    [Fact]
    public void Restock_window_flags_item_bought_a_week_ago()
    {
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = "FRV-1", UserId = "u", CreatedAtUtc = now.AddDays(-7),
            LineItems = [new OrderLineItem { ProductId = "limao", Quantity = 2 }]
        };
        var r = new FruviRecommendationEngine().RankProducts(Ctx(orders: [order], now: now));
        var limao = r.Single(x => x.ProductId == "limao");
        Assert.Equal("Hora de repor", limao.RecommendedBadge);
        Assert.Equal("limao", r[0].ProductId);
    }

    [Fact]
    public void Anonymous_visitor_gets_generic_ranking_without_errors()
    {
        var r = new FruviRecommendationEngine().RankProducts(Ctx());
        Assert.Equal(3, r.Count);
        Assert.All(r, x => Assert.NotEmpty(x.Reasons));
    }
}
