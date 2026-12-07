using Fruvi.Api.Endpoints;
using Fruvi.Domain.Entities;
using Xunit;

namespace Fruvi.Tests;

public class CompleteProfileTests
{
    private static string Photo(params byte[] bytes) => "data:image/jpeg;base64," + Convert.ToBase64String(bytes);

    [Fact]
    public void Avatar_aceita_personagem_com_fundo_e_foto_jpeg()
    {
        Assert.True(AvatarRules.IsValid("p05|uva"));
        Assert.True(AvatarRules.IsValid("f-banana|#009688"));
        Assert.True(AvatarRules.IsValid(Photo(0xFF, 0xD8, 0xFF, 0xE0, 1, 2)));
    }

    [Fact]
    public void Avatar_recusa_o_que_nao_conhece()
    {
        Assert.False(AvatarRules.IsValid("p25|uva"));
        Assert.False(AvatarRules.IsValid("p05|uva\n"));
        Assert.False(AvatarRules.IsValid("p05|red;\"><script>"));
        Assert.False(AvatarRules.IsValid("https://site.com/foto.jpg"));
        Assert.False(AvatarRules.IsValid("data:image/svg+xml;base64,PHN2Zz4="));
        Assert.False(AvatarRules.IsValid(Photo(0x89, 0x50, 0x4E, 0x47)));
        Assert.False(AvatarRules.IsValid(Photo(0xFF, 0xD8, 0xFF) + "\"onerror=x"));
        Assert.False(AvatarRules.IsValid("data:image/jpeg;base64," + new string('A', AvatarRules.MaxPhotoChars)));
    }

    [Fact]
    public void Pedido_leva_apto_e_bairro_do_endereco_salvo()
    {
        var a = new UserAddress { Street = "Rua das Uvas, 120", Complement = "Apto 42, bloco B", Neighborhood = "Centro", PlaceType = "condominio" };
        Assert.Equal("Rua das Uvas, 120 · Apto 42, bloco B · Centro", OrderEndpoints.DeliveryAddress("Rua das Uvas, 120", a));
        Assert.Equal("Rua das Uvas, 120 · Apto 42, bloco B · Centro", OrderEndpoints.DeliveryAddress(null, a));
        // outro endereco digitado, ou cadastro antigo sem tipo: fica como veio
        Assert.Equal("Outra rua, 1", OrderEndpoints.DeliveryAddress("Outra rua, 1", a));
        a.PlaceType = "";
        Assert.Equal("Rua das Uvas, 120", OrderEndpoints.DeliveryAddress(null, a));
        Assert.Equal("", OrderEndpoints.DeliveryAddress(null, null));
    }
}
