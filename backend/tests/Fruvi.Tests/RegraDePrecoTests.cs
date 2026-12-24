using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;

namespace Fruvi.Tests;

/// <summary>Regra do fundador: 35% sobre a tabela, depois compara com o mercado. Valores fictícios.</summary>
public class RegraDePrecoTests
{
    private static readonly PricingCosts Costs = new(0m, 0m, 0m, 0m, 0m, "pix");

    private static MarketSummary Market(int stores, decimal median, decimal price)
    {
        var pct = PricingGuard.Cents((price - median) * 100m / median);
        return new(stores, median, median, median, median, 0, price - median, pct, pct > 5m ? "above" : pct < -5m ? "below" : "aligned", []);
    }

    // tabela 10,00 → custo 9,00 → regra 13,50 → mínimo 10,35
    private static Advice Advise(decimal price, MarketSummary? market, decimal? previousCost = null) => PricingAdvisor.Recommend(new AdviceInput
    {
        Price = price, Cost = 9m, PreviousCost = previousCost, RulePrice = 13.50m, Costs = Costs, Minimum = PricingGuard.Minimum(9m, Costs, 15m, null),
        Market = market ?? new(0, null, null, null, null, null, null, null, "no_reference", [])
    });

    [Theory]
    [InlineData(2, 20.00, 14.85)] // longe do mercado: sobe só mais um pouco (10%)
    [InlineData(2, 16.50, 14.03)] // o espaço acaba antes dos 10%: para em 15% abaixo do mercado
    [InlineData(2, 15.00, 13.50)] // já está perto: fica nos 35%
    [InlineData(1, 20.00, 13.50)] // uma loja só não basta para subir
    public void Rule_is_compared_with_the_market(int stores, double median, double expected)
    {
        var market = Market(stores, (decimal)median, 12m);
        Assert.Equal((decimal)expected, PricingAdvisor.WithMarket(13.50m, market));
        var advice = Advise(12m, market);
        Assert.Equal(("raise", (decimal)expected), (advice.Action, advice.ProposedPrice));
    }

    [Fact]
    public void Rule_alone_never_makes_the_store_more_expensive_than_the_market()
    {
        Assert.Equal(("raise", 13m), (Advise(12m, Market(3, 13m, 12m)).Action, Advise(12m, Market(3, 13m, 12m)).ProposedPrice));
        Assert.Equal(("raise", 13m), (Advise(12m, Market(3, 13m, 12m), 8m).Action, Advise(12m, Market(3, 13m, 12m), 8m).ProposedPrice)); // custo subiu
        Assert.Equal(13m, Advise(10m, Market(3, 13m, 10m)).ProposedPrice); // abaixo do mínimo também para no mercado
        var keep = Advise(12m, Market(3, 11.80m, 12m));
        Assert.Equal(("keep", 12m), (keep.Action, keep.ProposedPrice));
        Assert.Contains("mais cara", keep.Reason);
    }

    [Fact]
    public void Without_market_the_rule_stands_and_cents_are_ignored()
    {
        Assert.Equal(("raise", 13.50m), (Advise(13.05m, null).Action, Advise(13.05m, null).ProposedPrice));
        Assert.Equal("keep", Advise(13.45m, null).Action);
        Assert.Null(PricingAdvisor.WithMarket(null, Market(3, 20m, 12m)));
    }

    [Fact]
    public void Period_all_starts_with_the_store()
    {
        var range = FinanceRanges.Parse("all", null, null, new DateTime(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc))!;
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 23)), (range.From, range.To));
    }
}
