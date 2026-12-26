using Fruvi.Api.Endpoints;
using Xunit;

namespace Fruvi.Tests;

public class GeoTests
{
    [Fact]
    public void Le_rua_bairro_e_diz_se_e_Jundiai()
    {
        var a = GeoEndpoints.Parse("""{"address":{"road":"Rua A","house_number":"10","suburb":"Centro","city":"Jundiaí"}}""");
        Assert.Equal(("Rua A", "10", "Centro", true), (a.Street, a.Number, a.Neighborhood, a.InCity));
    }

    [Fact]
    public void Outra_cidade_ou_resposta_vazia()
    {
        Assert.False(GeoEndpoints.Parse("""{"address":{"road":"Rua B","town":"Cabreúva"}}""").InCity);
        Assert.True(GeoEndpoints.Parse("""{"address":{"road":"Rua B","town":"Itupeva"}}""").InCity);
        Assert.Equal("", GeoEndpoints.Parse("""{"error":"Unable to geocode"}""").Street);
    }

    [Fact]
    public void Sete_cidades_e_nenhuma_outra()
    {
        Assert.Equal(7, DeliveryCities.All.Count);
        Assert.Equal("Várzea Paulista", DeliveryCities.Find(" VARZEA paulista "));
        Assert.Equal("Campo Limpo Paulista", DeliveryCities.Find("campo limpo paulista"));
        foreach (var fora in new[] { "Campinas", "Cabreúva", "São Paulo", "Jundiaí do Sul", "", null }) Assert.Equal("", DeliveryCities.Find(fora));
    }

    [Fact]
    public void Cidade_vai_junto_do_bairro_ate_o_pedido()
    {
        Assert.Equal("Centro · Valinhos", DeliveryCities.Join("Centro", "Valinhos"));
        Assert.Equal("Centro · Valinhos", DeliveryCities.Join("Centro · Jundiaí · SP", "Valinhos"));
        Assert.Equal("Vinhedo", DeliveryCities.Join("", "Vinhedo"));
        var a = new Fruvi.Domain.Entities.UserAddress { Street = "Rua B, 2", Neighborhood = "Centro · Valinhos", PlaceType = "casa" };
        Assert.Equal("Valinhos", DeliveryCities.Of(a));
        Assert.Equal("Valinhos", DeliveryCities.In(OrderEndpoints.DeliveryAddress("Rua B, 2", a)));
        // a tela antiga gravava Jundiaí para todo mundo: não vale como confirmação
        a.PlaceType = ""; a.Neighborhood = "Jundiaí · SP";
        Assert.Equal("", DeliveryCities.Of(a));
        Assert.Equal("", DeliveryCities.In("Rua Jundiaí, 10 · Centro"));
    }

    [Theory]
    [InlineData("Jundiaí", 15, 150)]
    [InlineData("Várzea Paulista", 15, 150)]
    [InlineData("Campo Limpo Paulista", 20, 150)]
    [InlineData("Louveira", 20, 150)]
    [InlineData("Itupeva", 20, 150)]
    [InlineData("Vinhedo", 30, 200)]
    [InlineData("Valinhos", 30, 200)]
    [InlineData("", 15, 150)]
    public void Taxa_de_cada_cidade(string cidade, int taxa, int gratis)
    {
        var rate = DeliveryCities.RateOf(cidade);
        var loja = new Fruvi.Domain.Entities.AppConfigSetting();
        Fruvi.Algorithms.Models.CartEvaluationResult Sacola(decimal valor) => new Fruvi.Algorithms.Services.FruviPricingEngine().EvaluateCart(
            new([new("x", 1, valor, "1 un", valor)], null, loja, [], DeliveryFeeExtra: rate.FeeExtra, FreeShippingExtra: rate.FreeExtra));
        Assert.Equal(taxa, Sacola(100m).DeliveryFee);
        Assert.Equal(taxa, Sacola(gratis - 0.01m).DeliveryFee);
        Assert.Equal(0m, Sacola(gratis).DeliveryFee);
        Assert.Equal(DeliveryCities.All.Order(), DeliveryCities.Rates.Select(r => r.City).Order());
    }
}
