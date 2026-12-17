using Fruvi.Api.Endpoints;
using Xunit;

namespace Fruvi.Tests;

public class DeliveryDaysTests
{
    [Fact]
    public void Sabado_entrega_domingo_nao()
    {
        Assert.True(DeliveryRules.IsBusinessDay(new DateTime(2026, 12, 19)));   // sábado
        Assert.False(DeliveryRules.IsBusinessDay(new DateTime(2026, 12, 20)));  // domingo
    }

    [Fact]
    public void Proximos_dias_incluem_sabado_e_pulam_domingo()
    {
        var dias = DeliveryRules.BusinessDays(new DateTime(2026, 12, 16), 5);   // quarta

        Assert.Equal(new[] { 17, 18, 19, 21, 22 }, dias.Select(d => d.Day));
    }
}
