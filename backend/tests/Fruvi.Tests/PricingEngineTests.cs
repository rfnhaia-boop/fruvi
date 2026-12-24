using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;

namespace Fruvi.Tests;

public class PricingEngineTests
{
    private readonly FruviPricingEngine _engine = new();

    private static Product Kg(string id = "banana-prata", decimal price = 10m, string unit = "1 kg") =>
        new() { Id = id, Name = id, Price = price, Unit = unit, SaleMode = "kg", Active = true, MarkupPct = 70m };

    private static Product Un(string id = "abacaxi-perola", decimal price = 8m, string unit = "1 un") =>
        new() { Id = id, Name = id, Price = price, Unit = unit, SaleMode = "un", Active = true, MarkupPct = 70m };

    private static readonly IReadOnlyCollection<Campaign> NoCampaigns = [];

    [Theory]
    [InlineData("1 kg", 10.00)]
    [InlineData("500g", 5.50)]
    [InlineData("2 kg", 19.00)]
    [InlineData("4 kg", 40.00)]
    [InlineData("5 kg (-5%)", 47.50)]
    [InlineData("10 kg (-10%)", 90.00)]
    [InlineData("15 kg (-15%)", 127.50)]
    [InlineData("20 kg (-15%)", 170.00)]
    [InlineData("1 kg · Pronta hoje", 10.00)]
    public void Kg_product_portions_match_app_rules(string label, double expected)
    {
        var line = _engine.ResolveLinePrice(Kg(), label, NoCampaigns);
        Assert.True(line.LabelRecognized);
        Assert.Equal((decimal)expected, line.UnitPrice);
    }

    [Fact]
    public void Kg_tier_discount_is_recomputed_on_server_even_if_label_lies()
    {
        // app manda "20 kg (-50%)": o servidor ignora o percentual do texto e aplica 15% (o máximo)
        var line = _engine.ResolveLinePrice(Kg(), "20 kg (-50%)", NoCampaigns);
        Assert.Equal(170.00m, line.UnitPrice);
    }

    [Theory]
    // promoção + peso param em 15% sobre o preço cheio (R$ 10/kg)
    [InlineData(5, "10 kg (-10%)", 85.50)]   // 5% e 10% somam 14,5%: cabe no teto (10 x 9,50 x 0,90)
    [InlineData(10, "10 kg (-10%)", 85.00)]  // 10% + 10% passaria de 15%: para em 85,00
    [InlineData(20, "10 kg (-10%)", 80.00)]  // promoção maior que 15% continua valendo: nunca mais caro por kg
    public void Kg_tier_and_promo_stop_at_15_percent(int promoPct, string label, double expected)
    {
        var camps = new List<Campaign> { new() { Id = "a", Active = true, DiscountPct = promoPct, ProductIdsCsv = "banana-prata" } };
        var line = _engine.ResolveLinePrice(Kg(), label, camps);
        Assert.Equal((decimal)expected, line.UnitPrice);
    }

    [Fact]
    public void Unknown_label_is_charged_as_full_unit()
    {
        var line = _engine.ResolveLinePrice(Kg(), "0.001 kg", NoCampaigns);
        Assert.False(line.LabelRecognized);
        Assert.Equal(10.00m, line.UnitPrice);
        Assert.Equal("1 kg", line.Label);
    }

    [Fact]
    public void Unit_product_family_portion()
    {
        var p = new Product { Id = "x", Price = 8m, Unit = "1 un", SaleMode = "kg" };
        Assert.Equal(15.20m, _engine.ResolveLinePrice(p, "2 un", NoCampaigns).UnitPrice);
        Assert.Equal(8m, _engine.ResolveLinePrice(Un(), "1 un", NoCampaigns).UnitPrice);
    }

    [Fact]
    public void Campaign_discount_applies_best_active_campaign()
    {
        var camps = new List<Campaign>
        {
            new() { Id = "a", Active = true, DiscountPct = 10m, ProductIdsCsv = "banana-prata" },
            new() { Id = "b", Active = true, DiscountPct = 15m, ProductIdsCsv = "uva,banana-prata" },
            new() { Id = "c", Active = false, DiscountPct = 50m, ProductIdsCsv = "banana-prata" }
        };
        var line = _engine.ResolveLinePrice(Kg(), "1 kg", camps);
        Assert.Equal(15m, line.PromoPct);
        Assert.Equal(8.50m, line.UnitPrice);
    }

    [Fact]
    public void Campaign_price_never_below_fifty_cents()
    {
        var camps = new List<Campaign> { new() { Id = "a", Active = true, DiscountPct = 90m, ProductIdsCsv = "banana-prata" } };
        Assert.Equal(0.50m, _engine.ResolveLinePrice(Kg(price: 1m), "1 kg", camps).UnitPrice);
    }

    private static Product Costed(decimal price, decimal cost)
    {
        var p = Kg(price: price);
        p.Cost = cost;
        return p;
    }

    [Fact]
    public void Discounts_never_go_below_cost_plus_minimum_margin()
    {
        var thin = Costed(11.50m, 9.20m); // já nos 20% da venda: não há o que descontar
        var camps = new List<Campaign> { new() { Id = "a", Active = true, DiscountPct = 15m, ProductIdsCsv = "banana-prata" } };
        Assert.Equal(0, thin.MaxOffPct);
        Assert.Equal(11.50m, _engine.ResolveLinePrice(thin, "1 kg", camps).UnitPrice);
        Assert.Equal(230m, _engine.ResolveLinePrice(thin, "20 kg", NoCampaigns).UnitPrice);

        var roomy = Costed(10m, 6.70m); // piso 8,38: cabe 15%
        Assert.Equal(15, roomy.MaxOffPct);
        Assert.Equal(90m, _engine.ResolveLinePrice(roomy, "10 kg", NoCampaigns).UnitPrice);
        Assert.Equal(170m, _engine.ResolveLinePrice(roomy, "20 kg", NoCampaigns).UnitPrice);
    }

    [Fact]
    public void Coupon_is_limited_to_the_room_above_the_floor()
    {
        var cfg = new AppConfigSetting { MinOrderForFreeShipping = 150m, StandardDeliveryFee = 15m };
        var items = new[] { new CartItemInput("a", 10, 10m, null, 9.50m), new CartItemInput("b", 1, 11.50m, null, 11.50m) };
        var r = _engine.EvaluateCart(new CartEvaluationRequest(items, "BEMVINDO15", cfg, [Welcome], 0));
        Assert.Equal(5m, r.CouponDiscount);
    }

    private static CartEvaluationRequest Cart(decimal unitPrice, int qty, string? coupon, int? prior, IReadOnlyCollection<Coupon> coupons, decimal minOrder = 150m)
        => new([new CartItemInput("banana-prata", qty, unitPrice)], coupon,
               new AppConfigSetting { MinOrderForFreeShipping = minOrder, StandardDeliveryFee = 15m }, coupons, prior);

    private static readonly Coupon Welcome = new() { Code = "BEMVINDO15", Type = "pct", Value = 0.15m, MinOrder = 50m, Active = true, FirstOrderOnly = true };

    [Fact]
    public void First_order_coupon_works_on_first_purchase()
    {
        var r = _engine.EvaluateCart(Cart(10m, 10, "bemvindo15", 0, [Welcome]));
        Assert.True(r.CouponValid);
        Assert.Equal(15m, r.CouponDiscount);
        Assert.Equal(100m - 15m + 15m, r.FinalTotal); // abaixo de 150 paga frete
    }

    [Fact]
    public void First_order_coupon_rejected_after_first_purchase()
    {
        var r = _engine.EvaluateCart(Cart(10m, 10, "BEMVINDO15", 3, [Welcome]));
        Assert.False(r.CouponValid);
        Assert.Equal(0m, r.CouponDiscount);
    }

    [Fact]
    public void Free_shipping_unlocks_at_min_order()
    {
        var r = _engine.EvaluateCart(Cart(15m, 10, null, 0, []));
        Assert.True(r.FreeShipping);
        Assert.Equal(150m, r.FinalTotal);
    }

    [Fact]
    public void Fixed_coupon_never_makes_total_negative()
    {
        var big = new Coupon { Code = "MEGA", Type = "fixed", Value = 500m, Active = true };
        var r = _engine.EvaluateCart(Cart(10m, 2, "MEGA", 0, [big]));
        Assert.Equal(20m, r.CouponDiscount);
        Assert.Equal(15m, r.FinalTotal); // só o frete
    }

    [Fact]
    public void Paused_coupon_is_rejected()
    {
        var paused = new Coupon { Code = "OFF", Type = "fixed", Value = 5m, Active = false };
        Assert.False(_engine.EvaluateCart(Cart(10m, 2, "OFF", 0, [paused])).CouponValid);
    }

    [Theory]
    [InlineData(4, 0, 5)]
    [InlineData(5, 5, 10)]
    [InlineData(10, 10, 15)]
    [InlineData(25, 15, null)]
    public void Bulk_kg_tiers(int kg, int pct, int? nextTier)
    {
        var r = _engine.EvaluateBulkKgTier(kg, 10m);
        Assert.Equal(pct, r.DiscountPct);
        Assert.Equal(nextTier, r.NextTierKg);
    }
}
