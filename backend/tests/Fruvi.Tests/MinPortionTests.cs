using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Domain.Entities;

namespace Fruvi.Tests;

/// <summary>Alho e o que mais se leva pouco: porções de 200g, 300g e 500g pelo peso exato do quilo.</summary>
public class MinPortionTests
{
    private readonly FruviPricingEngine _engine = new();
    private static Product Alho(int min = 200, decimal price = 31.59m, decimal cost = 0m) =>
        new() { Id = "alho-extra-tipo-7", Name = "Alho", Unit = "1 kg", SaleMode = "kg", Price = price, Cost = cost, Active = true, MinPortionG = min };

    [Theory]
    [InlineData("200g", 6.32)]
    [InlineData("300g", 9.48)]
    [InlineData("500g", 15.80)]
    [InlineData("1 kg", 31.59)]
    [InlineData("200g · Pronta hoje", 6.32)]
    public void Porcao_pequena_custa_o_peso_exato(string label, double expected)
    {
        var line = _engine.ResolveLinePrice(Alho(), label, []);
        Assert.True(line.LabelRecognized);
        Assert.Equal((decimal)expected, line.UnitPrice);
    }

    [Fact]
    public void Sem_porcao_minima_nada_muda()
    {
        Assert.Equal(17.37m, _engine.ResolveLinePrice(Alho(0), "500g", []).UnitPrice); // 0,55 do quilo, como sempre
        var line = _engine.ResolveLinePrice(Alho(0), "200g", []);
        Assert.False(line.LabelRecognized); // porção que não existe vira 1 kg
        Assert.Equal(31.59m, line.UnitPrice);
        Assert.False(_engine.ResolveLinePrice(Alho(300), "200g", []).LabelRecognized);
    }

    [Fact]
    public void Promocao_na_porcao_pequena_respeita_a_trava_de_20_por_cento()
    {
        var camp = new Campaign { Active = true, DiscountPct = 60, ProductIdsCsv = "alho-extra-tipo-7" };
        var line = _engine.ResolveLinePrice(Alho(price: 30m, cost: 20m), "200g", [camp]);
        Assert.True(line.UnitPrice >= 20m * 0.2m / 0.8m, $"{line.UnitPrice}");
    }

    [Theory]
    [InlineData("200g", 200, 0.2)]
    [InlineData("300g", 300, 0.3)]
    [InlineData("2× 200g", 400, 0.4)]
    public void Estoque_e_custo_saem_pelo_peso(string label, int grams, double units)
    {
        Assert.Equal(grams, StockControl.PerPortion(Alho(), label));
        Assert.Equal((decimal)units, CostUnits.PerPortion("kg", "1 kg", label).Units);
    }

    [Fact]
    public void Cliente_recebe_a_menor_porcao_e_a_trava_conta_com_ela()
    {
        var open = PublicProduct.DiscountCaps([], [new Coupon { Active = true, Type = "fixed", Value = 5 }], 0);
        Assert.True(open.For(Alho()) > open.For(Alho(0)));
        Assert.Equal(open("x", 31.59m), open.For(Alho(0)));
        var json = System.Text.Json.JsonSerializer.Serialize(PublicProduct.View(Alho(), 20));
        Assert.Contains("\"MinPortionG\":200", json);
    }
}
