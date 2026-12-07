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
        Assert.False(GeoEndpoints.Parse("""{"address":{"road":"Rua B","town":"Itupeva"}}""").InCity);
        Assert.Equal("", GeoEndpoints.Parse("""{"error":"Unable to geocode"}""").Street);
    }
}
